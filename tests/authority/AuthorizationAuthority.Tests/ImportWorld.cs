using System.Security.Cryptography;
using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Domain.Features.Sessions;
using AuthorizationAuthority.Infrastructure.Faults;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C13 WP1: an Authority world for the import-authorization service, the <c>RegisterImportedRecords</c> command and the content guard.
/// Everything the Authority decides from is set here directly: users, sessions, a team, two forms (a root form and a child form) with their
/// Authority-registered publications, and the importer's record_importer and form_user edges. Security commands run through the real
/// <see cref="SecurityCommandService"/>; <see cref="Settle"/> stands for the projector and the archive (projection caught up, journal anchored).
/// </summary>
internal sealed class ImportWorld
{
    public const string Issuer = "https://issuer.test";

    public Guid Org { get; } = Guid.CreateVersion7();
    public Guid OtherOrg { get; } = Guid.CreateVersion7();
    public Guid Importer { get; } = Guid.CreateVersion7();
    public Guid Other { get; } = Guid.CreateVersion7();
    public Guid Administrator { get; } = Guid.CreateVersion7();
    public Guid OrganizationOwner { get; } = Guid.CreateVersion7();
    public Guid Designer { get; } = Guid.CreateVersion7();
    public Guid Team { get; } = Guid.CreateVersion7();
    public Guid FormA { get; } = Guid.CreateVersion7();
    public Guid FormB { get; } = Guid.CreateVersion7();
    public Guid VersionA { get; } = Guid.CreateVersion7();
    public Guid VersionB { get; } = Guid.CreateVersion7();
    public Guid Relationship { get; } = Guid.CreateVersion7();
    public Guid FileField { get; } = Guid.CreateVersion7();
    public byte[] LayoutA { get; } = RandomNumberGenerator.GetBytes(32);
    public byte[] LayoutB { get; } = RandomNumberGenerator.GetBytes(32);

    public InMemoryAuthorityStore Store { get; } = new();
    public ImportAuthorizationOptions Options { get; } = new();
    public HumanCommandStepUpGate StepUp { get; set; } = HumanCommandStepUpGate.Create(HumanCommandStepUpGate.SyntheticMode, "Testing", "TestIdentityProvider");
    public Dictionary<Guid, string> Sessions { get; } = [];
    public MutableClock Clock { get; } = new(DateTimeOffset.UtcNow);

    public ImportWorld()
    {
        foreach (var org in new[] { Org, OtherOrg })
        {
            Store.Organizations.Add(new OrganizationAuthorizationState { OrganizationId = org, AuthorizationRevision = 7, ProjectionAppliedRevision = 7, ProjectionZedToken = "zed-7", CheckpointEnforcementModeName = CheckpointEnforcementModes.Asynchronous }.WithJournalDigest());
        }

        foreach (var user in new[] { Importer, Other, Administrator, OrganizationOwner, Designer })
        {
            AddUser(Org, user);
        }

        foreach (var form in new[] { FormA, FormB })
        {
            AddResource(ResourceTypeNames.FormDefinition, form, null);
        }

        AddResource(ResourceTypeNames.Team, Team, null);
        AddEdge(ResourceTypeNames.Team, Team, "member", Importer);
        AddEdge(ResourceTypeNames.Organization, Org, OrganizationRoleNames.SystemAdministrator, Administrator);
        AddEdge(ResourceTypeNames.Organization, Org, OrganizationRoleNames.OrganizationOwner, OrganizationOwner);
        AddEdge(ResourceTypeNames.Organization, Org, OrganizationRoleNames.Designer, Designer);
        AddEdge(ResourceTypeNames.FormDefinition, FormA, "designer", Designer);
        foreach (var form in new[] { FormA, FormB })
        {
            AddEdge(ResourceTypeNames.FormDefinition, form, CommandPlanner.RecordImporterRelation, Importer);
            AddEdge(ResourceTypeNames.FormDefinition, form, "form_user", Importer);
            AddEdge(ResourceTypeNames.FormDefinition, form, "form_user", Other);
        }

        Publish(FormA, 1, VersionA, LayoutA);
        Publish(FormB, 1, VersionB, LayoutB);
    }

    public OrganizationAuthorizationState State => Store.Organizations.Single(o => o.OrganizationId == Org);

    public ImportAuthorizationService Service => new(Store, Clock, Options, StepUp);

    public SecurityCommandService Commands => new(Store, new NoOpFaultInjector(), Clock, FieldSearchApprovalGate.Unavailable, humanCommandGate: StepUp);

    public static VerifiedActor Actor(Guid user) => new(Issuer, user.ToString("D"), "enterpriseforms-api");

    public static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    public void AddUser(Guid organizationId, Guid user)
    {
        if (!Store.Bindings.Any(b => b.OrganizationId == organizationId && b.AuthorityUserId == user))
        {
            Store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = organizationId, AuthorityUserId = user, IdentityIssuerUri = Issuer, IdentitySubjectIdentifier = user.ToString("D"), IdentityBindingEnabled = true });
        }

        var session = NewSession(user, organizationId);
        if (organizationId == Org)
        {
            Sessions[user] = session;
        }
    }

    /// <summary>A live session of the user (digest, base64).</summary>
    public string NewSession(Guid user, Guid? organizationId = null)
    {
        var digest = RandomNumberGenerator.GetBytes(32);
        var binding = Store.Bindings.Single(b => b.OrganizationId == (organizationId ?? Org) && b.AuthorityUserId == user);
        Store.Sessions.Add(new AuthenticatedSession
        {
            AuthenticatedSessionId = Guid.CreateVersion7(),
            OrganizationId = organizationId ?? Org,
            IdentityBindingId = binding.IdentityBindingId,
            SessionSecretDigest = digest,
            SessionCreatedOn = Clock.GetUtcNow(),
            SessionExpiresOn = Clock.GetUtcNow().AddDays(5),
            SessionLastSeenOn = Clock.GetUtcNow(),
            SessionIdleTimeoutSeconds = 6 * 24 * 3600,
            CreatedByWorkloadName = "test",
        });
        return Convert.ToBase64String(digest);
    }

    public void AddResource(string type, Guid id, Guid? parent) => Store.Resources.Add(new AuthorityResource
    {
        AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = type, ResourceEntityId = id, ParentResourceEntityId = parent, ResourceLifecycleState = ResourceLifecycleStates.Active,
    });

    public AuthorityRelationshipEdge AddEdge(string type, Guid id, string relation, Guid user)
    {
        var edge = new AuthorityRelationshipEdge
        {
            AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = type, ResourceEntityId = id, RelationshipName = relation,
            SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = user, SubjectRelationName = string.Empty,
        };
        Store.Edges.Add(edge);
        return edge;
    }

    /// <summary>Removes an active desired-state edge (a revocation committed by some other command).</summary>
    public void RemoveEdge(string type, Guid id, string relation, Guid user)
    {
        var edge = Store.Edges.Single(e => e.ResourceTypeName == type && e.ResourceEntityId == id && e.RelationshipName == relation && e.SubjectEntityId == user && e.RemovedBySecurityCommandId is null);
        edge.RemovedBySecurityCommandId = Guid.CreateVersion7();
    }

    /// <summary>Registers a form version as the C-188 flow does: a Registered publication and the registered published version.</summary>
    public void Publish(Guid form, int number, Guid businessVersion, byte[] layout)
    {
        Store.Publications.Add(new FormVersionPublication
        {
            FormVersionPublicationId = Guid.CreateVersion7(), OrganizationId = Org, FormDefinitionId = form, FormVersionNumber = number, BusinessFormVersionId = businessVersion, LayoutDigest = layout,
            PublicationStateName = FormVersionPublicationStates.Registered, PreparedOn = Clock.GetUtcNow(), ResolvedOn = Clock.GetUtcNow(),
        });
        Store.PublishedVersions.Add(new PublishedFormVersion { PublishedFormVersionId = Guid.CreateVersion7(), OrganizationId = Org, FormDefinitionId = form, FormVersionNumber = number, LayoutDigest = layout });
    }

    /// <summary>The projector and the archive caught up: the gate opens at the current revision.</summary>
    public void Settle()
    {
        State.ProjectionAppliedRevision = State.AuthorizationRevision;
        State.ProjectionZedToken = "zed-" + State.AuthorizationRevision;
        foreach (var entry in Store.Journal)
        {
            entry.ArchiveDeliveryState = ArchiveDeliveryStates.Anchored;
        }

        foreach (var command in Store.Commands.Where(c => c.CommandStateName == SecurityCommandStates.CommittedAwaitingProjection))
        {
            command.CommandStateName = SecurityCommandStates.Effective;
        }
    }

    public static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    public static string RandomHex() => Hex(RandomNumberGenerator.GetBytes(32));

    public ImportApprovedItem Root(int row, string path, Guid? record = null, string? digest = null, IReadOnlyList<ImportDocumentEntry>? documents = null) =>
        new(row, path, null, FormA, VersionA, record ?? Guid.CreateVersion7(), null, digest ?? RandomHex(), documents ?? []);

    public ImportApprovedItem Child(int row, string path, string parent, Guid? record = null) =>
        new(row, path, parent, FormB, VersionB, record ?? Guid.CreateVersion7(), Relationship, RandomHex(), []);

    public ApproveImportRequest Approval(IReadOnlyList<ImportApprovedItem> items, Guid? job = null, string? session = null, string owner = ImportOwnerSubjectKinds.User, Guid? team = null,
        IReadOnlyList<ImportApprovedFormVersion>? forms = null, string? stepUp = HumanCommandStepUpGate.SyntheticStepUpEvidence)
    {
        var versions = forms ?? new List<ImportApprovedFormVersion>
        {
            new(FormA, VersionA, Hex(LayoutA)),
            new(FormB, VersionB, Hex(LayoutB)),
        }.Where(f => items.Any(i => i.FormDefinitionId == f.FormDefinitionId)).ToList();
        return new ApproveImportRequest(Org, session ?? Sessions[Importer], job ?? Guid.CreateVersion7(), RandomHex(), RandomHex(), RandomHex(), owner, team, versions, items, stepUp);
    }

    public Task<ImportAuthorizationResult> ApproveAsync(ApproveImportRequest request, Guid? user = null) => Service.ApproveAsync(Actor(user ?? Importer), request, Guid.CreateVersion7(), Ct);

    public static ImportedRecordRegistration Registration(ImportAuthorizedItem item, Guid? ownerTeam = null) =>
        new(item.ItemPath, item.FormRecordId, item.FormDefinitionId, item.FormVersionId, item.ItemCandidateDigestHex, item.ParentFormRecordId, item.FormRelationshipDefinitionId, ownerTeam);

    public async Task<IReadOnlyList<ImportAuthorizedItem>> ItemsAsync(Guid authorization, params string[] paths) =>
        (await Service.CheckAsync(Actor(Importer), authorization, new CheckImportRequest(Org, Sessions[Importer], paths), Guid.CreateVersion7(), Ct)).Items;

    public SecurityCommandRequest Batch(Guid authorization, IReadOnlyList<ImportedRecordRegistration> items, int attempt = 1, string? session = null) =>
        new(Org, SecurityCommandKind.RegisterImportedRecords, new ResourceRef(ResourceKind.Organization, Org), State.AuthorizationRevision,
            JsonSerializer.SerializeToElement(new RegisterImportedRecordsPayload(authorization, attempt, session ?? Sessions[Importer], items), CanonicalJson.Options));

    public async Task<OperationStatus> RegisterAsync(Guid authorization, IReadOnlyList<ImportedRecordRegistration> items, int attempt = 1, Guid? user = null, string? session = null, string? key = null)
    {
        var status = await Commands.SubmitAsync(Actor(user ?? Importer), Batch(authorization, items, attempt, session), key ?? "import-batch-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), Ct);
        Settle();
        return status;
    }

    /// <summary>Commits a first content head for a registered record directly (the content protocol itself is covered by <see cref="ImportContentGuardTests"/>).</summary>
    public RecordContentHead Head(Guid record) => Store.Heads.Single(h => h.FormRecordId == record);
}

/// <summary>A settable clock for expiry tests.</summary>
internal sealed class MutableClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now = Now.Add(by);
}
