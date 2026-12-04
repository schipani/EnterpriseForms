using System.Reflection;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormDesigner;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.RelatedForms;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C16 (OD-AI-7, OD-AI-8): business side of form archive and field lifecycle. Archive and unarchive need the design permission
/// (404 otherwise) and the organization owner (403 otherwise), submit the Authority command with the step-up marker and mirror the
/// decision on the business row with an audit event; the catalogue hides archived forms unless a designer asks; record creation and
/// imports refuse an archived form; a field lifecycle change is audited and never touches values; publish refuses retired fields.
/// The Authority's own enforcement is covered by <c>FormArchiveTests</c> in the Authority test project.
/// </summary>
public sealed class C16FormLifecycleTests
{
    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid Me = Guid.CreateVersion7();
    private static readonly RequestContext Context = new(Org, Me, "https://issuer.invalid", "subject", "Tester", "assertion", Guid.CreateVersion7());
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ChangeFormArchiveStateRequest Archive(long revision = 1) => new(revision, "synthetic test form", UseDevelopmentStepUp: true);

    // ---- archive / unarchive ----

    [Fact]
    public async Task ADesignerWhoIsNotTheOrganizationOwnerIsForbiddenAndNoCommandIsSubmitted()
    {
        var fake = new FakeForm();
        var error = await Assert.ThrowsAsync<BusinessException>(() => fake.Handlers(designAllowed: true, ownerAllowed: false).ArchiveAsync(Context, fake.Definition.FormDefinitionId, Archive(), "key-1", Ct));
        Assert.Equal((403, "FORBIDDEN"), (error.HttpStatusCode, error.ErrorCode));
        Assert.Empty(fake.Commands);
        Assert.Equal(FormLifecycleStatuses.Active, fake.Definition.LifecycleStatus);
        Assert.Empty(fake.AuditEvents);
    }

    [Fact]
    public async Task WithoutTheDesignPermissionTheFormIsNotFound()
    {
        var fake = new FakeForm();
        var error = await Assert.ThrowsAsync<BusinessException>(() => fake.Handlers(designAllowed: false, ownerAllowed: true).ArchiveAsync(Context, fake.Definition.FormDefinitionId, Archive(), "key-1", Ct));
        Assert.Equal(404, error.HttpStatusCode);
        Assert.Empty(fake.Commands);
        Assert.Equal(0, fake.ScopesOpened);
    }

    [Fact]
    public async Task TheOwnerArchivesThroughTheAuthorityAndTheRowAndAuditFollowThenUnarchiveRestores()
    {
        var fake = new FakeForm();
        var handlers = fake.Handlers(designAllowed: true, ownerAllowed: true);
        await handlers.ArchiveAsync(Context, fake.Definition.FormDefinitionId, Archive(), "key-1", Ct);
        var command = Assert.Single(fake.Commands);
        Assert.Equal(SecurityCommandKind.ArchiveFormDefinition, command.CommandKind);
        Assert.Equal((ProtectedResourceKind.FormDefinition, fake.Definition.FormDefinitionId), (command.Resource.ResourceKind, command.Resource.ResourceId));
        Assert.Equal("synthetic-development-step-up", command.CommandPayload.GetProperty("step_up_evidence").GetString());
        Assert.Equal(FormLifecycleStatuses.Archived, fake.Definition.LifecycleStatus);
        Assert.Equal(2, fake.Definition.FormDefinitionRevision);
        var archived = Assert.Single(fake.AuditEvents);
        Assert.Equal(AuditActions.FormArchived, archived.EventAction);
        AssertCatalogued(archived);

        // Re-sending the same change: no second command or audit event.
        await handlers.ArchiveAsync(Context, fake.Definition.FormDefinitionId, Archive(2), "key-2", Ct);
        Assert.Single(fake.Commands);

        await handlers.UnarchiveAsync(Context, fake.Definition.FormDefinitionId, Archive(2), "key-3", Ct);
        Assert.Equal(SecurityCommandKind.UnarchiveFormDefinition, fake.Commands[^1].CommandKind);
        Assert.Equal(FormLifecycleStatuses.Active, fake.Definition.LifecycleStatus);
        Assert.Equal(AuditActions.FormUnarchived, fake.AuditEvents[^1].EventAction);
    }

    [Fact]
    public async Task AStaleRevisionOrAMissingReasonChangesNothing()
    {
        var fake = new FakeForm();
        var handlers = fake.Handlers(designAllowed: true, ownerAllowed: true);
        Assert.Equal(409, (await Assert.ThrowsAsync<BusinessException>(() => handlers.ArchiveAsync(Context, fake.Definition.FormDefinitionId, Archive(7), "key-1", Ct))).HttpStatusCode);
        Assert.Equal(422, (await Assert.ThrowsAsync<BusinessException>(() => handlers.ArchiveAsync(Context, fake.Definition.FormDefinitionId, Archive() with { ChangeReason = " " }, "key-1", Ct))).HttpStatusCode);
        Assert.Empty(fake.Commands);
        Assert.Equal(FormLifecycleStatuses.Active, fake.Definition.LifecycleStatus);
    }

    [Fact]
    public async Task WhenTheAuthorityAlreadyHoldsTheStateTheBusinessRowConverges()
    {
        var fake = new FakeForm { RejectWith = FormDesignerHandlers.FormLifecycleUnchangedCode };
        await fake.Handlers(designAllowed: true, ownerAllowed: true).ArchiveAsync(Context, fake.Definition.FormDefinitionId, Archive(), "key-1", Ct);
        Assert.Equal(FormLifecycleStatuses.Archived, fake.Definition.LifecycleStatus);
        Assert.Equal(AuditActions.FormArchived, Assert.Single(fake.AuditEvents).EventAction);
    }

    [Fact]
    public async Task AnAuthorityRefusalLeavesTheRowUnchanged()
    {
        var fake = new FakeForm { RejectWith = "FORBIDDEN" };
        await Assert.ThrowsAsync<AuthorityClientException>(() => fake.Handlers(designAllowed: true, ownerAllowed: true).ArchiveAsync(Context, fake.Definition.FormDefinitionId, Archive(), "key-1", Ct));
        Assert.Equal(FormLifecycleStatuses.Active, fake.Definition.LifecycleStatus);
        Assert.Empty(fake.AuditEvents);
    }

    // ---- catalogue ----

    [Fact]
    public async Task ArchivedFormsAreHiddenUnlessADesignerAsksForThem()
    {
        var fake = new FakeForm();
        fake.Definition.LifecycleStatus = FormLifecycleStatuses.Archived;
        Assert.Empty(await fake.Handlers(designAllowed: true).ListAsync(Context, Ct));
        var listed = Assert.Single(await fake.Handlers(designAllowed: true).ListAsync(Context, Ct, includeArchived: true));
        Assert.Equal(FormLifecycleStatuses.Archived, listed.LifecycleStatus);
        Assert.Empty(await fake.Handlers(designAllowed: false, createAllowed: true).ListAsync(Context, Ct, includeArchived: true));
    }

    // ---- record creation and imports ----

    [Fact]
    public void RecordCreationRefusesAnArchivedFormFromTheRowOrFromTheAuthorityDecision()
    {
        var error = Assert.Throws<BusinessException>(() => FormArchival.ThrowIfArchived(new FormDefinition { LifecycleStatus = FormLifecycleStatuses.Archived }));
        Assert.Equal((409, "FORM_ARCHIVED"), (error.HttpStatusCode, error.ErrorCode));
        FormArchival.ThrowIfArchived(new FormDefinition { LifecycleStatus = FormLifecycleStatuses.Active });
        Assert.Equal("FORM_ARCHIVED", Assert.Throws<BusinessException>(() => FormArchival.ThrowIfArchived(new PermissionDecision(false, "FORM_ARCHIVED", 1, 1, null, Guid.Empty))).ErrorCode);
        FormArchival.ThrowIfArchived(new PermissionDecision(false, "FORBIDDEN", 1, 1, null, Guid.Empty)); // another refusal is not refined
    }

    [Fact]
    public async Task AnImportIntoAnArchivedFormIsRefused()
    {
        var fake = new FakeForm();
        fake.Definition.LifecycleStatus = FormLifecycleStatuses.Archived;
        var error = await Assert.ThrowsAsync<BusinessException>(() => ImportCatalog.LoadAsync(fake.Scope(), Org, fake.Definition.FormDefinitionId, 3, Ct));
        Assert.Equal("FORM_ARCHIVED", error.ErrorCode);
    }

    // ---- field lifecycle ----

    [Fact]
    public async Task RetiringAFieldIsAuditedAndTouchesNoValueThenReinstateRestores()
    {
        var fake = new FakeForm();
        var handlers = fake.Handlers(designAllowed: true);
        var retired = await handlers.ChangeFieldLifecycleAsync(Context, fake.Definition.FormDefinitionId, fake.Field.FieldDefinitionId, new ChangeFieldLifecycleRequest(FieldLifecycleStatuses.Retired, 1, "replaced by email"), Ct);
        Assert.Equal(FieldLifecycleStatuses.Retired, retired.LifecycleStatus);
        Assert.Equal(2, fake.Field.FieldDefinitionRevision);
        var audit = Assert.Single(fake.AuditEvents);
        Assert.Equal(AuditActions.FieldRetired, audit.EventAction);
        AssertCatalogued(audit);
        // The scope stub refuses every value, group or attachment method: nothing but the field row was read or written.

        Assert.Equal(409, (await Assert.ThrowsAsync<BusinessException>(() => handlers.ChangeFieldLifecycleAsync(Context, fake.Definition.FormDefinitionId, fake.Field.FieldDefinitionId, new ChangeFieldLifecycleRequest(FieldLifecycleStatuses.Deprecated, 1), Ct))).HttpStatusCode);
        Assert.Equal(422, (await Assert.ThrowsAsync<BusinessException>(() => handlers.ChangeFieldLifecycleAsync(Context, fake.Definition.FormDefinitionId, fake.Field.FieldDefinitionId, new ChangeFieldLifecycleRequest("Deleted", 2), Ct))).HttpStatusCode);
        var reinstated = await handlers.ChangeFieldLifecycleAsync(Context, fake.Definition.FormDefinitionId, fake.Field.FieldDefinitionId, new ChangeFieldLifecycleRequest(FieldLifecycleStatuses.Available, 2), Ct);
        Assert.Equal(FieldLifecycleStatuses.Available, reinstated.LifecycleStatus);
        Assert.Equal(AuditActions.FieldReinstated, fake.AuditEvents[^1].EventAction);
        Assert.Equal(fake.Field.FieldKey, reinstated.FieldKey); // identity and key unchanged
    }

    [Fact]
    public async Task WithoutTheDesignPermissionAFieldLifecycleCannotChange()
    {
        var fake = new FakeForm();
        var error = await Assert.ThrowsAsync<BusinessException>(() => fake.Handlers(designAllowed: false).ChangeFieldLifecycleAsync(Context, fake.Definition.FormDefinitionId, fake.Field.FieldDefinitionId, new ChangeFieldLifecycleRequest(FieldLifecycleStatuses.Retired, 1), Ct));
        Assert.Equal(404, error.HttpStatusCode);
        Assert.Equal(FieldLifecycleStatuses.Available, fake.Field.LifecycleStatus);
    }

    [Fact]
    public void PublishingRefusesEveryPlacedRetiredFieldByKeyAndAllowsDeprecatedOnes()
    {
        FieldDefinition Field(string key, string status) => new() { FieldDefinitionId = Guid.CreateVersion7(), FieldKey = key, LifecycleStatus = status };
        var phone = Field("phone", FieldLifecycleStatuses.Retired);
        var fax = Field("fax", FieldLifecycleStatuses.Retired);
        var email = Field("email", FieldLifecycleStatuses.Deprecated);
        var unplacedRetired = Field("pager", FieldLifecycleStatuses.Retired);
        var error = Assert.Throws<BusinessException>(() => FormDesignerHandlers.RefuseRetiredFields([phone.FieldDefinitionId, fax.FieldDefinitionId, email.FieldDefinitionId], [phone, fax, email, unplacedRetired]));
        Assert.Equal((422, "FIELD_RETIRED"), (error.HttpStatusCode, error.ErrorCode));
        Assert.Equal(["fax", "phone"], error.FieldKeys);
        FormDesignerHandlers.RefuseRetiredFields([email.FieldDefinitionId], [phone, email, unplacedRetired]);
    }

    private static void AssertCatalogued(AuditEvent auditEvent)
    {
        var shown = AuditEventCatalog.Entries[auditEvent.EventAction].Shown.Select(r => r.Key);
        var withheld = AuditEventCatalog.Entries[auditEvent.EventAction].Withheld.Select(r => r.Key);
        var keys = JsonDocument.Parse(auditEvent.EventMetadataJson).RootElement.EnumerateObject().Select(p => p.Name);
        Assert.All(keys, key => Assert.Contains(key, shown.Concat(withheld)));
    }

    private sealed class FakeForm
    {
        public FormDefinition Definition { get; } = new() { FormDefinitionId = Guid.CreateVersion7(), TenantId = Org, FormDefinitionName = "Synthetic", FormDefinitionRevision = 1 };

        public FieldDefinition Field { get; }

        public List<AuditEvent> AuditEvents { get; } = [];

        public List<SecurityCommandRequest> Commands { get; } = [];

        public int ScopesOpened { get; private set; }

        public string? RejectWith { get; init; }

        public FakeForm() => Field = new FieldDefinition { FieldDefinitionId = Guid.CreateVersion7(), FormDefinitionId = Definition.FormDefinitionId, FieldKey = "phone", FieldDisplayName = "Phone", FieldDataType = "String", LifecycleStatus = FieldLifecycleStatuses.Available, FieldDefinitionRevision = 1 };

        public FormDesignerHandlers Handlers(bool designAllowed, bool? ownerAllowed = null, bool createAllowed = false)
        {
            var authority = Stubs.Create<IAuthorizationAuthorityClient>((method, args) =>
            {
                switch (method.Name)
                {
                    case nameof(IAuthorizationAuthorityClient.CheckPermissionAsync):
                        var check = (PermissionCheckRequest)args[1]!;
                        var allowed = check.RequestedAction == ProtectedAction.ManageOrganization ? ownerAllowed ?? designAllowed : check.RequestedAction == ProtectedAction.CreateRecord ? createAllowed : designAllowed;
                        return Task.FromResult(new PermissionDecision(allowed, null, 9, 9, null, Guid.Empty));
                    case nameof(IAuthorizationAuthorityClient.CheckPermissionsBatchAsync):
                        return Task.FromResult<IReadOnlyList<PermissionDecision>>(((IReadOnlyList<PermissionCheckRequest>)args[1]!).Select(c => new PermissionDecision(c.RequestedAction == ProtectedAction.CreateRecord ? createAllowed : designAllowed, null, 9, 9, null, Guid.Empty)).ToList());
                    case nameof(IAuthorizationAuthorityClient.SubmitSecurityCommandAsync):
                        Commands.Add((SecurityCommandRequest)args[1]!);
                        return RejectWith is { } code
                            ? Task.FromException<SecurityCommandResult>(new AuthorityClientException(code, 409, false, code))
                            : Task.FromResult(new SecurityCommandResult(Guid.CreateVersion7(), SecurityCommandStatus.Effective, 10, 10, "Open", null, Guid.Empty));
                    default:
                        throw new NotSupportedException(method.Name);
                }
            });
            var store = Stubs.Create<IBusinessStore>((_, _) =>
            {
                ScopesOpened++;
                return Task.FromResult(Scope());
            });
            return new FormDesignerHandlers(store, authority, new AuthorityCommandAwaiter(authority, TimeProvider.System), TimeProvider.System, null!);
        }

        public IBusinessScope Scope() => Stubs.Create<IBusinessScope>((method, args) => method.Name switch
        {
            nameof(IBusinessScope.FindFormDefinitionAsync) => (object?)Task.FromResult<FormDefinition?>((Guid)args[1]! == Definition.FormDefinitionId ? Definition : null),
            nameof(IBusinessScope.GetFormDefinitionsAsync) => Task.FromResult(new List<FormDefinition> { Definition }),
            nameof(IBusinessScope.GetFormDefinitionTranslationsAsync) => Task.FromResult(new List<FormDefinitionTranslation>()),
            nameof(IBusinessScope.GetFormDefinitionIdsWithDraftAsync) => Task.FromResult(new HashSet<Guid>()),
            nameof(IBusinessScope.GetFormVersionSummariesAsync) => Task.FromResult(new List<FormVersion>()),
            nameof(IBusinessScope.FindFieldDefinitionAsync) => Task.FromResult<FieldDefinition?>((Guid)args[1]! == Field.FieldDefinitionId ? Field : null),
            nameof(IBusinessScope.GetFieldDefinitionsAsync) => Task.FromResult(new List<FieldDefinition> { Field }),
            nameof(IBusinessScope.GetFieldOptionsAsync) => Task.FromResult(new List<FieldOption>()),
            nameof(IBusinessScope.GetGroupDefinitionsAsync) => Task.FromResult(new List<GroupDefinition>()),
            nameof(IBusinessScope.GetRelationshipDefinitionsAsync) => Task.FromResult(new List<FormRelationshipDefinition>()),
            nameof(IBusinessScope.FindDraftAsync) => Task.FromResult<FormDraft?>(null),
            nameof(IBusinessScope.AddAuditEvent) => Record((AuditEvent)args[0]!),
            nameof(IBusinessScope.CommitAsync) => Task.CompletedTask,
            nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
            _ => throw new NotSupportedException(method.Name),
        });

        private object? Record(AuditEvent auditEvent)
        {
            AuditEvents.Add(auditEvent);
            return null;
        }
    }

    public class Stub<T> : DispatchProxy
        where T : class
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = (method, _) => throw new NotSupportedException(method.Name);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args ?? []);
    }

    private static class Stubs
    {
        public static T Create<T>(Func<MethodInfo, object?[], object?> handler)
            where T : class
        {
            var proxy = DispatchProxy.Create<T, Stub<T>>();
            ((Stub<T>)(object)proxy).Handler = handler;
            return proxy;
        }
    }
}
