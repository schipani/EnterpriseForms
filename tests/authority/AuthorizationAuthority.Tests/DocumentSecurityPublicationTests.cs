using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§9.2, §9.4): document-security settings in registered publications. Settings are validated against the
/// organization policy and availability; a loosening relative to the governing (latest registered) entry needs step-up at Prepare, is
/// bound to the staged manifest digest and the baseline version, and is re-validated by Resolve; the compatibility path
/// <c>RegisterPublishedFormVersion</c> applies the same check. The step-up evidence is never kept in a normalized payload.
/// </summary>
public sealed class DocumentSecurityPublicationTests
{
    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid Form = Guid.CreateVersion7();
    private static readonly Guid Designer = Guid.CreateVersion7();
    private static readonly Guid Documents = Guid.CreateVersion7();
    private static readonly Guid Notes = Guid.CreateVersion7();

    private static readonly FieldSearchApprovalGate Gate = FieldSearchApprovalGate.Create(FieldSearchApprovalGate.SyntheticMode, "Testing", "TestIdentityProvider");

    private const string StepUp = FieldSearchApprovalGate.SyntheticStepUpEvidence;

    private static readonly PublishedDocumentSecuritySettings SecuredOnly = new([DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, DocumentSecurityLevels.Secured);

    private readonly InMemoryAuthorityStore store = new();

    public DocumentSecurityPublicationTests()
    {
        store.Organizations.Add(new OrganizationAuthorizationState { OrganizationId = Org, AuthorizationRevision = 3, ProjectionAppliedRevision = 3 });
        store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = Org, AuthorityUserId = Designer, IdentityIssuerUri = "https://idp", IdentitySubjectIdentifier = Designer.ToString("N"), IdentityBindingEnabled = true });
        store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = Form, ResourceLifecycleState = ResourceLifecycleStates.Active });
        store.Edges.Add(new AuthorityRelationshipEdge
        {
            AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = Form, RelationshipName = "designer",
            SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = Designer, SubjectRelationName = string.Empty,
        });
        store.Policies.Add(new OrganizationProtectionPolicy { OrganizationProtectionPolicyId = Guid.CreateVersion7(), OrganizationId = Org, MinimumFieldClassification = "Public", PlaintextInternalFieldsPermitted = true, PlaintextSearchPermitted = true, PlaintextDowngradePermitted = true, SearchPolicyRevision = 1 });
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PublishedFieldEntry File(PublishedDocumentSecuritySettings? settings) => new(Documents, "File", "Confidential", "ApplicationEncrypted", "Documents", DocumentSecurity: settings);

    private static PublishedFieldEntry NotesEntry(PublishedDocumentSecuritySettings? settings = null) => new(Notes, "String", "Internal", "Standard", "Notes", DocumentSecurity: settings);

    private static string Digest(int number) => string.Concat(Enumerable.Repeat(((byte)number).ToString("x2", System.Globalization.CultureInfo.InvariantCulture), 32));

    private BoundActor Actor => new(new VerifiedActor("https://idp", Designer.ToString("N"), "test"), store.Bindings.Single());

    private FormVersionPublication? Pending => store.Publications.SingleOrDefault(p => p.PublicationStateName == FormVersionPublicationStates.Pending);

    private async Task<CommandPlan> RunAsync(SecurityCommandKind kind, object payload)
    {
        CommandPlan plan;
        await using (var scope = await store.BeginScopeAsync(Ct))
        {
            var graph = new DesiredStateGraph(store.Edges.Where(e => e.RemovedBySecurityCommandId is null).ToList());
            var request = new SecurityCommandRequest(Org, kind, new ResourceRef(ResourceKind.FormDefinition, Form), 3, JsonSerializer.SerializeToElement(payload, CanonicalJson.Options));
            plan = await CommandPlanner.PlanAsync(scope, Org, Actor, request, graph, Ct, Gate, DateTimeOffset.UtcNow);
        }

        var command = Guid.CreateVersion7();
        if (plan.PublishedVersion is { } version)
        {
            version.RegisteredBySecurityCommandId = command;
            store.PublishedVersions.Add(version);
        }

        foreach (var binding in plan.NewFieldFormBindings)
        {
            store.AddFieldFormBindingForTest(binding);
        }

        foreach (var resolved in plan.ResolvedPublications)
        {
            resolved.ResolvedBySecurityCommandId = command;
            resolved.ResolvedOn = DateTimeOffset.UtcNow;
        }

        if (plan.NewPublication is { } publication)
        {
            publication.PreparedBySecurityCommandId = command;
            publication.PreparedOn = DateTimeOffset.UtcNow;
            await using var scope = await store.BeginScopeAsync(Ct);
            scope.AddFormVersionPublication(publication);
        }

        return plan;
    }

    private Task<CommandPlan> RegisterAsync(int number, string? stepUp, params PublishedFieldEntry[] fields) =>
        RunAsync(SecurityCommandKind.RegisterPublishedFormVersion, new RegisterPublishedFormVersionPayload(Form, number, Digest(number), fields, StepUpEvidence: stepUp));

    private async Task<Guid> PrepareAsync(int number, string? stepUp, params PublishedFieldEntry[] fields)
    {
        var businessVersion = Guid.CreateVersion7();
        await RunAsync(SecurityCommandKind.PrepareFormVersionPublication, new PrepareFormVersionPublicationPayload(Form, businessVersion, number, Digest(number), fields, "Intake", stepUp));
        return businessVersion;
    }

    private Task<CommandPlan> ResolveAsync(Guid businessVersion, int number) =>
        RunAsync(SecurityCommandKind.ResolveFormVersionPublication, new ResolveFormVersionPublicationPayload(Form, businessVersion, number, Digest(number), FormVersionPublicationResolutions.Registered));

    private static async Task<string> RefusedAsync(Func<Task> action) => (await Assert.ThrowsAsync<AuthorityException>(action)).ErrorCode;

    [Fact]
    public async Task APreFeatureEntryAndATighteningNeedNoStepUp()
    {
        await RegisterAsync(1, null, File(null), NotesEntry());
        await RegisterAsync(2, null, File(SecuredOnly), NotesEntry());
        Assert.Equal(2, store.PublishedVersions.Count);
    }

    [Fact]
    public async Task TheCompatibilityPathNeedsStepUpForALoosening()
    {
        await RegisterAsync(1, null, File(SecuredOnly));
        // Back to the pre-feature default adds Protected to the permitted set: a loosening.
        Assert.Equal(DocumentSecurityErrorCodes.LooseningRequiresStepUp, await RefusedAsync(() => RegisterAsync(2, null, File(null))));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, await RefusedAsync(() => RegisterAsync(2, "forged", File(null))));
        var plan = await RegisterAsync(2, StepUp, File(null));
        Assert.DoesNotContain(StepUp, plan.NormalizedPayloadJson, StringComparison.Ordinal);
        Assert.Equal(2, store.PublishedVersions.Max(v => v.FormVersionNumber));
    }

    [Fact]
    public async Task ALooseningIsConfirmedAtPrepareBoundToTheManifestAndRegisteredByResolve()
    {
        await RegisterAsync(1, null, File(SecuredOnly));
        Assert.Equal(DocumentSecurityErrorCodes.LooseningRequiresStepUp, await RefusedAsync(() => PrepareAsync(2, null, File(null))));
        Assert.Null(Pending);

        var business = await PrepareAsync(2, StepUp, File(null));
        var pending = Pending!;
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(pending.FieldManifestJson)), pending.DocumentSecurityConfirmationDigest);
        Assert.Equal(1, pending.DocumentSecurityBaselineVersionNumber);
        await ResolveAsync(business, 2);
        Assert.Equal(FormVersionPublicationStates.Registered, store.Publications.Single().PublicationStateName);
        Assert.Equal(2, store.PublishedVersions.Max(v => v.FormVersionNumber));
    }

    [Fact]
    public async Task ResolveRefusesALooseningWhoseConfirmationNoLongerMatches()
    {
        await RegisterAsync(1, null, File(SecuredOnly));

        // The staged manifest changed after its confirmation (the confirmation was bound to another digest).
        var business = await PrepareAsync(2, StepUp, File(null));
        Pending!.DocumentSecurityConfirmationDigest = new byte[32];
        Assert.Equal(DocumentSecurityErrorCodes.LooseningConfirmationStale, await RefusedAsync(() => ResolveAsync(business, 2)));
        Assert.Equal(FormVersionPublicationStates.Pending, Pending!.PublicationStateName);

        // The confirmation was taken against another baseline.
        Pending!.DocumentSecurityConfirmationDigest = SHA256.HashData(Encoding.UTF8.GetBytes(Pending!.FieldManifestJson));
        Pending!.DocumentSecurityBaselineVersionNumber = 0;
        Assert.Equal(DocumentSecurityErrorCodes.LooseningConfirmationStale, await RefusedAsync(() => ResolveAsync(business, 2)));

        // No confirmation at all (a prepare that was not a loosening at the time is judged again at Resolve).
        Pending!.DocumentSecurityConfirmationDigest = null;
        Assert.Equal(DocumentSecurityErrorCodes.LooseningConfirmationStale, await RefusedAsync(() => ResolveAsync(business, 2)));
        Assert.Equal(1, store.PublishedVersions.Max(v => v.FormVersionNumber));
    }

    [Fact]
    public async Task APublicationWithoutLooseningRegistersWithoutAnyConfirmation()
    {
        await RegisterAsync(1, null, File(null));
        var business = await PrepareAsync(2, null, File(SecuredOnly));
        Assert.Null(Pending!.DocumentSecurityConfirmationDigest);
        await ResolveAsync(business, 2);
        Assert.Equal(2, store.PublishedVersions.Max(v => v.FormVersionNumber));
    }

    [Fact]
    public async Task TheBaselineIsTheLatestRegisteredEntryContainingTheFieldEvenWhenALaterVersionDroppedIt()
    {
        await RegisterAsync(1, null, File(SecuredOnly), NotesEntry());
        await RegisterAsync(2, null, NotesEntry()); // the File field is not in version 2
        // Version 3 brings the field back with the pre-feature default: still a loosening against version 1's entry.
        Assert.Equal(DocumentSecurityErrorCodes.LooseningRequiresStepUp, await RefusedAsync(() => RegisterAsync(3, null, File(null), NotesEntry())));
        await RegisterAsync(3, StepUp, File(null), NotesEntry());
    }

    [Theory]
    [InlineData("notes")]
    [InlineData("protected-only")]
    [InlineData("default-not-permitted")]
    [InlineData("below-minimum")]
    [InlineData("unknown")]
    public async Task InvalidSettingsAreRefusedAtEveryPublicationPath(string invalid)
    {
        var entry = invalid switch
        {
            "notes" => NotesEntry(SecuredOnly),
            "protected-only" => File(new PublishedDocumentSecuritySettings([DocumentSecurityLevels.Protected], DocumentSecurityLevels.Protected, DocumentSecurityLevels.Protected)),
            "default-not-permitted" => File(new PublishedDocumentSecuritySettings([DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, DocumentSecurityLevels.Protected)),
            "below-minimum" => File(new PublishedDocumentSecuritySettings([DocumentSecurityLevels.Secured, DocumentSecurityLevels.Protected], DocumentSecurityLevels.Protected, DocumentSecurityLevels.Protected)),
            _ => File(new PublishedDocumentSecuritySettings(["Bogus"], DocumentSecurityLevels.Secured, DocumentSecurityLevels.Secured)),
        };
        Assert.Equal(DocumentSecurityErrorCodes.FieldSettingsInvalid, await RefusedAsync(() => RegisterAsync(1, StepUp, entry)));
        Assert.Equal(DocumentSecurityErrorCodes.FieldSettingsInvalid, await RefusedAsync(() => PrepareAsync(1, StepUp, entry)));
        Assert.Empty(store.PublishedVersions);
        Assert.Null(Pending);
    }

    [Fact]
    public async Task ResolveRevalidatesAgainstTheCurrentOrganizationPolicy()
    {
        // A field that permits only Protected is valid nowhere in DS-1; a Secured-only field becomes invalid if the policy no longer permits
        // Secured. The prepare passed under the default policy; the policy changed before Resolve.
        await RegisterAsync(1, null, File(null));
        var business = await PrepareAsync(2, null, File(SecuredOnly));
        store.DocumentSecurityPolicies.Add(new AuthorizationAuthority.Domain.Features.DocumentSecurity.OrganizationDocumentSecurityPolicy
        {
            OrganizationDocumentSecurityPolicyId = Guid.CreateVersion7(), OrganizationId = Org, PermittedDocumentSecurityLevels = "Protected", MinimumDocumentSecurityLevel = DocumentSecurityLevels.Secured, DocumentSecurityPolicyRevision = 1,
        });
        Assert.Equal(DocumentSecurityErrorCodes.FieldSettingsInvalid, await RefusedAsync(() => ResolveAsync(business, 2)));
        Assert.Equal(FormVersionPublicationStates.Pending, Pending!.PublicationStateName);
    }
}
