using System.Reflection;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.FormDesigner;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.RelatedForms;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14 contract-test world for the designer: one form with a text field, a dropdown (one active and one inactive option), a notes
/// field, a document collection and a related form list, held in memory behind the real <see cref="FormDesignerHandlers"/>. The
/// Authority stub grants or denies the design and create-record permissions, stages and registers published versions (keeping the staged
/// field manifests) and answers record discovery with nothing. Stage B proves the same behaviour on the real stack.
/// </summary>
public sealed class C14FormsWorld
{
    public static readonly Guid Org = Guid.CreateVersion7();
    public static readonly Guid Me = Guid.CreateVersion7();
    public static readonly RequestContext Context = new(Org, Me, "https://issuer.invalid", "subject", "Tester", "assertion", Guid.CreateVersion7());

    public C14FormsWorld()
    {
        Definition = new FormDefinition { FormDefinitionId = Guid.CreateVersion7(), TenantId = Org, FormDefinitionName = "Intake", FormDefinitionDescription = "Intake of a case", FormDefinitionRevision = 1, LifecycleStatus = "Active" };
        Catalog =
        [
            Field(NameField, "full_name", "Full name", "String"),
            Field(StatusField, "case_status", "Status", "Option"),
            Field(NotesField, "notes_text", "Notes", "String"),
            Field(FilesField, "case_files", "Files", "File"),
        ];
        Options =
        [
            new FieldOption { FieldOptionId = ActiveOption, FieldDefinitionId = StatusField, OptionKey = "active", OptionDisplayText = "Active", OptionSortOrder = 1, IsActive = true },
            new FieldOption { FieldOptionId = ClosedOption, FieldDefinitionId = StatusField, OptionKey = "closed", OptionDisplayText = "Closed <old>", OptionSortOrder = 2, IsActive = false },
        ];
        Relationships =
        [
            new FormRelationshipDefinition { FormRelationshipDefinitionId = AddressList, TenantId = Org, ParentFormDefinitionId = Definition.FormDefinitionId, ChildFormDefinitionId = ChildForm.FormDefinitionId, RelationshipDefinitionKey = "addresses", RelationshipDisplayName = "Addresses", MinimumChildCount = 0, MaximumChildCount = 5, LifecycleStatus = "Active" },
        ];
    }

    public static Guid NameField { get; } = Guid.CreateVersion7();

    public static Guid StatusField { get; } = Guid.CreateVersion7();

    public static Guid NotesField { get; } = Guid.CreateVersion7();

    public static Guid FilesField { get; } = Guid.CreateVersion7();

    public static Guid ActiveOption { get; } = Guid.CreateVersion7();

    public static Guid ClosedOption { get; } = Guid.CreateVersion7();

    public static Guid AddressList { get; } = Guid.CreateVersion7();

    public FormDefinition Definition { get; }

    public FormDefinition ChildForm { get; } = new() { FormDefinitionId = Guid.CreateVersion7(), TenantId = Org, FormDefinitionName = "Address", LifecycleStatus = "Active" };

    public List<FieldDefinition> Catalog { get; }

    public List<FieldOption> Options { get; }

    public List<FormRelationshipDefinition> Relationships { get; }

    public List<FormVersion> Versions { get; } = [];

    public FormDraft? Draft { get; private set; }

    public List<FormDefinitionTranslation> NameTranslations { get; } = [];

    public List<AuditEvent> AuditEvents { get; } = [];

    /// <summary>The field manifests the Authority staged, one per published version (OD-C14-10 A: translations never enter them).</summary>
    public List<JsonElement> Registrations { get; } = [];

    /// <summary>BL-DOCSEC-01 DS-1: when set, the Authority refuses a Prepare whose payload it returns an exception for (for example a loosening without step-up).</summary>
    public Func<JsonElement, Exception?>? PrepareRefusal { get; set; }

    public int Commits { get; private set; }

    public int ScopesOpened { get; private set; }

    public bool DesignAllowed { get; set; } = true;

    public bool CreateAllowed { get; set; } = true;

    /// <summary>G21-F-01: the organization-owner decision (ManageOrganization), needed to change a form's version behaviour; off by default.</summary>
    public bool OwnerAllowed { get; set; }

    /// <summary>When set, the store refuses the next commit with this exception (a concurrent write, as the database would).</summary>
    public Exception? CommitFailure { get; set; }

    /// <summary>Applied to the form definition when <see cref="CommitFailure"/> fires (the concurrent writer's effect).</summary>
    public Action? ConcurrentWrite { get; set; }

    /// <summary>Run once just before the next commit succeeds: another transaction's write that landed between this one's read and commit.</summary>
    public Action? BeforeCommit { get; set; }

    /// <summary>Run once when the next definition row lock is granted: a write that committed while this transaction waited for the lock.</summary>
    public Action? WhileWaitingForLock { get; set; }

    /// <summary>How many times the definition row was locked (<see cref="IBusinessScope.LockFormDefinitionAsync"/>).</summary>
    public int DefinitionLocks { get; private set; }

    private AuthorityPendingFormVersionPublication? pending;

    private int? registered;

    private FieldDefinition Field(Guid id, string key, string name, string type) => new()
    {
        FieldDefinitionId = id, FormDefinitionId = Definition.FormDefinitionId, FieldKey = key, FieldDisplayName = name, FieldDataType = type,
        FieldClassification = type == "File" ? "Confidential" : "Internal", FieldProtectionMode = type == "File" ? "ApplicationEncrypted" : "Standard", OptionSelectionMode = "Single",
    };

    public FormDesignerHandlers Handlers(EnterpriseForms.Application.Features.FormRecords.Values.IOptionAvailabilitySource? availability = null)
    {
        var authority = Stubs.Create<IAuthorizationAuthorityClient>((method, args) => method.Name switch
        {
            nameof(IAuthorizationAuthorityClient.CheckPermissionAsync) => Task.FromResult(Decide(((PermissionCheckRequest)args[1]!).RequestedAction)),
            nameof(IAuthorizationAuthorityClient.CheckPermissionsBatchAsync) => Task.FromResult<IReadOnlyList<PermissionDecision>>(((IReadOnlyList<PermissionCheckRequest>)args[1]!).Select(r => Decide(r.RequestedAction)).ToList()),
            nameof(IAuthorizationAuthorityClient.DiscoverAuthorizedRecordsAsync) => Task.FromResult(new RecordDiscoveryPage([], 9, null)),
            nameof(IAuthorizationAuthorityClient.SubmitSecurityCommandAsync) => Submit((SecurityCommandRequest)args[1]!),
            _ => throw new NotSupportedException(method.Name),
        });
        var fieldSearch = Stubs.Create<IFieldSearchPolicyAuthority>((method, _) => method.Name switch
        {
            nameof(IFieldSearchPolicyAuthority.GetFieldSearchCapabilitiesAsync) => Task.FromResult(new AuthorityFieldSearchCapabilities(Definition.FormDefinitionId, true, 1, 9, [],
                new AuthorityFieldSearchConfiguration(false, true, string.Empty, registered, [], PendingPublication: pending), Guid.Empty, pending is not null)),
            _ => throw new NotSupportedException(method.Name),
        });
        var store = Stubs.Create<IBusinessStore>((_, _) =>
        {
            ScopesOpened++;
            return Task.FromResult(Scope());
        });
        return new FormDesignerHandlers(store, authority, new AuthorityCommandAwaiter(authority, TimeProvider.System), TimeProvider.System, null!, fieldSearch, availabilitySource: availability);
    }

    private PermissionDecision Decide(ProtectedAction action) =>
        new(action switch
        {
            ProtectedAction.DesignForm => DesignAllowed,
            ProtectedAction.CreateRecord => CreateAllowed,
            ProtectedAction.ManageOrganization => OwnerAllowed,
            _ => false,
        }, null, 9, 9, null, Guid.Empty);

    private Task<SecurityCommandResult> Submit(SecurityCommandRequest request)
    {
        var payload = request.CommandPayload;
        switch (request.CommandKind)
        {
            case SecurityCommandKind.PrepareFormVersionPublication:
                if (PrepareRefusal?.Invoke(payload) is { } refusal)
                {
                    return Task.FromException<SecurityCommandResult>(refusal);
                }

                Registrations.Add(payload.Clone());
                pending = new AuthorityPendingFormVersionPublication(payload.GetProperty("form_version_id").GetGuid(), payload.GetProperty("form_version_number").GetInt32(), payload.GetProperty("layout_digest_hex").GetString()!, DateTimeOffset.UtcNow, Guid.CreateVersion7());
                break;
            case SecurityCommandKind.RegisterFormDefinition:
                break;
            case SecurityCommandKind.ResolveFormVersionPublication:
                Assert.NotNull(pending);
                Assert.Equal(pending!.LayoutDigestHex, payload.GetProperty("layout_digest_hex").GetString());
                registered = pending.FormVersionNumber;
                pending = null;
                break;
            default:
                throw new NotSupportedException(request.CommandKind.ToString());
        }

        return Task.FromResult(new SecurityCommandResult(Guid.CreateVersion7(), SecurityCommandStatus.Effective, 10, 10, "Open", null, Guid.Empty));
    }

    private IBusinessScope Scope() => Stubs.Create<IBusinessScope>((method, args) => method.Name switch
    {
        nameof(IBusinessScope.FindFormDefinitionAsync) => (object?)Task.FromResult(Forms().FirstOrDefault(f => f.FormDefinitionId == (Guid)args[1]! && f.TenantId == (Guid)args[0]!)),
        nameof(IBusinessScope.LockFormDefinitionAsync) => Lock((Guid)args[0]!, (Guid)args[1]!),
        nameof(IBusinessScope.GetFormDefinitionsAsync) => Task.FromResult(Forms().Where(f => f.TenantId == (Guid)args[0]!).ToList()),
        nameof(IBusinessScope.GetFormDefinitionTranslationsAsync) => Task.FromResult(NameTranslations.Where(t => t.TenantId == (Guid)args[0]! && ((IReadOnlyCollection<Guid>)args[1]!).Contains(t.FormDefinitionId) && t.TranslationRemovedOn is null).ToList()),
        nameof(IBusinessScope.AddFormDefinitionTranslation) => Add(NameTranslations, (FormDefinitionTranslation)args[0]!),
        nameof(IBusinessScope.AddFormDefinition) => Add(CreatedForms, (FormDefinition)args[0]!),
        nameof(IBusinessScope.FindDraftAsync) => Task.FromResult(Draft),
        nameof(IBusinessScope.AddDraft) => SetDraft((FormDraft)args[0]!),
        nameof(IBusinessScope.GetFormVersionsAsync) => Task.FromResult(Versions.OrderByDescending(v => v.VersionNumber).ToList()),
        nameof(IBusinessScope.GetFormVersionSummariesAsync) => Task.FromResult(Versions.Where(v => ((IReadOnlyCollection<Guid>)args[0]!).Contains(v.FormVersionId)).ToList()),
        nameof(IBusinessScope.GetFormDefinitionIdsWithDraftAsync) => Task.FromResult(Draft is null ? new HashSet<Guid>() : [Draft.FormDefinitionId]),
        nameof(IBusinessScope.FindFormVersionAsync) => Task.FromResult(Versions.FirstOrDefault(v => v.FormVersionId == (Guid)args[0]!)),
        nameof(IBusinessScope.AddFormVersion) => Add(Versions, (FormVersion)args[0]!),
        nameof(IBusinessScope.GetFieldDefinitionsAsync) => Task.FromResult(Catalog.ToList()),
        nameof(IBusinessScope.GetFieldOptionsAsync) => Task.FromResult(Options.ToList()),
        nameof(IBusinessScope.GetGroupDefinitionsAsync) => Task.FromResult(new List<GroupDefinition>()),
        nameof(IBusinessScope.GetRelationshipDefinitionsAsync) => Task.FromResult(Relationships.ToList()),
        nameof(IBusinessScope.GetFormRecordsAsync) => Task.FromResult(new List<Domain.Features.FormRecords.FormRecord>()),
        nameof(IBusinessScope.AddAuditEvent) => Add(AuditEvents, (AuditEvent)args[0]!),
        nameof(IBusinessScope.CommitAsync) => Commit(),
        nameof(IBusinessScope.LockFormPublicationAsync) => Task.CompletedTask,
        nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
        _ => throw new NotSupportedException(method.Name),
    });

    private IEnumerable<FormDefinition> Forms() => new[] { Definition, ChildForm }.Concat(CreatedForms);

    /// <summary>Forms created through <see cref="FormDesignerHandlers.CreateAsync"/>.</summary>
    public List<FormDefinition> CreatedForms { get; } = [];

    private static object? Add<T>(List<T> list, T item)
    {
        list.Add(item);
        return null;
    }

    private object? SetDraft(FormDraft draft)
    {
        Draft = draft;
        return null;
    }

    private Task<FormDefinition?> Lock(Guid tenantId, Guid formDefinitionId)
    {
        DefinitionLocks++;
        var waited = WhileWaitingForLock;
        WhileWaitingForLock = null;
        waited?.Invoke();
        return Task.FromResult(Forms().FirstOrDefault(f => f.FormDefinitionId == formDefinitionId && f.TenantId == tenantId));
    }

    private Task Commit()
    {
        var concurrent = BeforeCommit;
        BeforeCommit = null;
        concurrent?.Invoke();
        if (CommitFailure is { } failure)
        {
            CommitFailure = null;
            ConcurrentWrite?.Invoke();
            return Task.FromException(failure);
        }

        Commits++;
        return Task.CompletedTask;
    }

    // ---- layout builders (v3 JSON as a designer client writes it) ----

    public static string Text(string text, string? digest = null) => digest is null ? JsonSerializer.Serialize(new { text }) : JsonSerializer.Serialize(new { text, sourceDigest = digest });

    /// <summary>A v3 draft layout placing every element; <paramref name="translations"/> are raw JSON fragments merged into the elements.</summary>
    public static string DraftLayout(string sourceLanguage = "en", string? titleTranslations = null, string? sectionTranslations = null, string? nameTranslations = null, string? statusTranslations = null,
        string? optionTranslations = null, string? filesTranslations = null, string? listTranslations = null, string statusLabel = "Status", int schemaVersion = 3)
    {
        static string Extra(string name, string? json) => json is null ? string.Empty : $",\"{name}\":{json}";
        return $$"""
            {"layoutSchemaVersion":{{schemaVersion}},"sourceLanguage":"{{sourceLanguage}}","title":"Intake"{{Extra("titleTranslations", titleTranslations)}},"sections":[
              {"sectionKey":"main","title":"Main","description":"About the case","gridColumns":4{{Extra("translations", sectionTranslations)}},"elements":[
                {"kind":"field","fieldDefinitionId":"{{NameField}}","control":"text","label":"Full name","helpText":"As on the identity card","placeholder":"First and last","required":true{{Extra("translations", nameTranslations)}}},
                {"kind":"field","fieldDefinitionId":"{{StatusField}}","control":"select","label":"{{statusLabel}}"{{Extra("translations", statusTranslations)}}{{Extra("optionTranslations", optionTranslations)}}},
                {"kind":"field","fieldDefinitionId":"{{NotesField}}","control":"textarea","label":"Notes"},
                {"kind":"documentCollection","fieldDefinitionId":"{{FilesField}}","label":"Files"{{Extra("translations", filesTranslations)}}},
                {"kind":"relatedFormList","formRelationshipDefinitionId":"{{AddressList}}","label":"Addresses"{{Extra("translations", listTranslations)}}}]}]}
            """;
    }

    public async Task SaveAsync(FormDesignerHandlers handlers, string layout) =>
        await handlers.SaveDraftAsync(Context, Definition.FormDefinitionId, new Contracts.Features.SaveDraftRequest(Draft?.DraftRevision ?? 0, layout), CancellationToken.None);

    public async Task<Contracts.Features.FormVersionResponse> PublishAsync(FormDesignerHandlers handlers, string reason) =>
        await handlers.PublishAsync(Context, Definition.FormDefinitionId, new Contracts.Features.PublishFormRequest(Draft!.DraftRevision, Versions.Count, reason), CancellationToken.None);

    public class Stub<T> : DispatchProxy
        where T : class
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = (method, _) => throw new NotSupportedException(method.Name);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args ?? []);
    }

    public static class Stubs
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
