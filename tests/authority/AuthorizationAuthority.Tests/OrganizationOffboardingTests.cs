using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.OrganizationOffboarding;
using AuthorizationAuthority.Application.Features.PlatformOperators;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Application.Features.SearchIndex;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Keys;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.Retention;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Domain.Features.RecordChallenges;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Domain.Features.Sessions;
using AuthorizationAuthority.Infrastructure.Archive;
using AuthorizationAuthority.Infrastructure.Faults;
using AuthorizationAuthority.Infrastructure.Signing;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// C17 organization offboarding (PB-13, OD-AI-17) through the real service over the in-memory store and archive: PB13-19 two-person
/// destructive stages, PB13-20 the Authority write fence against concurrent writes, PB13-21 legal holds and immutable evidence on the
/// receipt, PB13-22 restart/retry idempotence without reinstating access, PB13-23 no re-enable from stale state (including an AuthorityDb
/// restore and platform-journal replay), PB13-25 no key deletion and other organizations unaffected, PB13-26 receipt access recorded.
/// The Docker/PostgreSQL path (guard triggers, real transaction rollback) is deferred to C19.
/// </summary>
public sealed partial class OrganizationOffboardingTests : IDisposable
{
    private const string OwnerIssuer = "https://idp.test.invalid";
    private const string OperatorIssuer = "https://platform-operators.test.invalid/";
    private const string Justification = "Customer contract ended; offboarding verified with the customer (TICKET-17)";
    private const string Reason = "Our contract ends this month; please offboard the organization";
    private const string Synthetic = PlatformOperatorEvidenceKinds.SyntheticDevelopmentJws;
    private static readonly FieldSearchApprovalGate StepUp = FieldSearchApprovalGate.Create(FieldSearchApprovalGate.SyntheticMode, "Testing", "TestIdentityProvider");

    private readonly Guid org = Guid.CreateVersion7();
    private readonly Guid otherOrg = Guid.CreateVersion7();
    private readonly Guid owner = Guid.CreateVersion7();
    private readonly Guid secondOwner = Guid.CreateVersion7();
    private readonly Guid member = Guid.CreateVersion7();
    private readonly Guid otherOwner = Guid.CreateVersion7();
    private readonly Guid record = Guid.CreateVersion7();
    private readonly Guid exportJob = Guid.CreateVersion7();
    private readonly byte[] manifest = SHA256.HashData("manifest"u8);
    private readonly InMemoryAuthorityStore store = new();
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero));
    private readonly SwitchableArchive archive = new();
    private readonly RecordingAlerts alerts = new();
    private readonly Op alice;
    private readonly Op blake;
    private readonly Op casey;

    public OrganizationOffboardingTests()
    {
        store.Organizations.Add(new OrganizationAuthorizationState { OrganizationId = org, OrganizationDisplayName = "Riverside Clinic", AuthorizationRevision = 5, ProjectionAppliedRevision = 5 });
        store.Organizations.Add(new OrganizationAuthorizationState { OrganizationId = otherOrg, OrganizationDisplayName = "Harbour Legal", AuthorizationRevision = 2, ProjectionAppliedRevision = 2 });
        foreach (var (organization, user) in new[] { (org, owner), (org, secondOwner), (org, member), (otherOrg, otherOwner) })
        {
            store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = organization, AuthorityUserId = user, IdentityIssuerUri = OwnerIssuer, IdentitySubjectIdentifier = "user-" + user.ToString("N"), IdentityBindingEnabled = true });
        }

        store.Edges.Add(Edge(org, ResourceTypeNames.Organization, org, OrganizationRoleNames.OrganizationOwner, owner));
        store.Edges.Add(Edge(org, ResourceTypeNames.Organization, org, OrganizationRoleNames.OrganizationOwner, secondOwner));
        store.Edges.Add(Edge(org, ResourceTypeNames.FormRecord, record, "owner", member));
        store.Edges.Add(Edge(otherOrg, ResourceTypeNames.Organization, otherOrg, OrganizationRoleNames.OrganizationOwner, otherOwner));
        foreach (var organization in new[] { org, otherOrg })
        {
            store.Keys.Add(new IntegrityKeyRegistration { IntegrityKeyRegistrationId = Guid.CreateVersion7(), OrganizationId = organization, ProviderName = "local", ProviderKeyName = "key-" + organization.ToString("N"), CurrentSigningKeyVersion = 2, KeyRegisteredOn = clock.GetUtcNow(), KeyModifiedOn = clock.GetUtcNow() });
        }

        store.Sessions.Add(Session(org, owner));
        store.Sessions.Add(Session(org, member));
        store.Sessions.Add(Session(otherOrg, otherOwner));
        store.RecordUnlocks.Add(new RecordAccessUnlock { RecordAccessUnlockId = Guid.CreateVersion7(), OrganizationId = org, FormRecordId = record, AuthorityUserId = member, AuthenticatedSessionId = Guid.CreateVersion7(), ChallengePolicyVersion = 1, UnlockAuthorizationRevision = 5, UnlockIssuedOn = clock.GetUtcNow(), UnlockExpiresOn = clock.GetUtcNow().AddMinutes(15) });
        alice = Seed("Alice Operator");
        blake = Seed("Blake Operator");
        casey = Seed("Casey Operator");
    }

    public void Dispose()
    {
        foreach (var key in new[] { alice.Key, blake.Key, casey.Key })
        {
            key.Dispose();
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PlatformOperatorPolicy Platform => PlatformOperatorPolicy.Create(new PlatformOperatorOptions { Mode = PlatformOperatorPolicy.SyntheticMode }, "Testing");

    private PlatformJournal Journal => new(store, archive, alerts, clock);

    private OrganizationOffboardingOptions Options { get; } = new() { ProviderBackupRetentionDays = 35 };

    /// <summary>A fresh service instance per call, as after a process restart: nothing is held in memory between calls.</summary>
    private OrganizationOffboardingService Service => new(store, Platform, new PlatformOperatorEvidenceVerifier(Platform), Journal, StepUp, alerts, Options, clock, ExportEvidence);

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (review B1): whether the retained-version hook returns Authority-verified evidence. The tests stand in for WP-D's
    /// <c>GetPublishedExportDocumentInventoryAsync</c> with counts consistent with the publication (no retained versions); false is the
    /// unwired default (no evidence), under which nothing can be bound or destroyed.
    /// </summary>
    private bool retainedVersionsVerified = true;

    /// <summary>The retained (non-current) versions among the published (included) and withheld versions the hook reports.</summary>
    private (int Included, int Withheld) retainedVersions;

    private IOffboardingExportEvidence ExportEvidence => new AuthorityOffboardingExportEvidence(new TestRetainedVersions(() => retainedVersionsVerified, retainedVersions.Included, retainedVersions.Withheld));

    /// <summary>The retention engine with the same export evidence port as the offboarding service.</summary>
    private RetentionPurgeService Retention => new(store, null!, null!, ContentRevisionCoordinator.WithoutIndex, null!, clock, ExportEvidence);

    internal sealed class TestRetainedVersions(Func<bool> verified, int includedRetained = 0, int withheldRetained = 0, int includedRemoved = 0, int withheldRemoved = 0) : IOffboardingRetainedVersionEvidence
    {
        public Task<OffboardingRetainedVersionEvidence?> GetAsync(IAuthorityScope scope, ExportAuthorization exportAuthorization, CancellationToken cancellationToken) =>
            Task.FromResult(verified()
                ? new OffboardingRetainedVersionEvidence(exportAuthorization.PublishedDocumentCount - includedRetained - includedRemoved, includedRetained, exportAuthorization.PublishedWithheldDocumentCount - withheldRetained - withheldRemoved,
                    withheldRetained, new string('e', 64), includedRemoved, withheldRemoved)
                : null);
    }

    private static async Task<string> RefusedAsync(Func<Task> action) => (await Assert.ThrowsAsync<AuthorityException>(action)).ErrorCode;

    private sealed record Op(Guid Id, string Subject, string KeyId, ECDsa Key)
    {
        public VerifiedActor Actor => new(OperatorIssuer, Subject, "platform-console");
    }

    private Op Seed(string name, string? subject = null)
    {
        var op = new Op(Guid.CreateVersion7(), subject ?? "operator-" + Guid.NewGuid().ToString("N"), "key-" + Guid.NewGuid().ToString("N")[..12], ECDsa.Create(ECCurve.NamedCurves.nistP256));
        store.PlatformOperators.Add(new PlatformOperator
        {
            PlatformOperatorId = op.Id, OperatorIssuerUri = OperatorIssuer, OperatorSubjectIdentifier = op.Subject, OperatorDisplayName = name, OperatorEvidenceKindName = Synthetic,
            SyntheticApprovalKeyIdentifier = op.KeyId, SyntheticApprovalPublicKey = op.Key.ExportSubjectPublicKeyInfo(), OperatorProvisionedOn = clock.GetUtcNow(), OperatorStatusChangedOn = clock.GetUtcNow(),
        });
        return op;
    }

    private static AuthorityRelationshipEdge Edge(Guid organizationId, string type, Guid id, string relation, Guid user) => new()
    {
        AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = organizationId, ResourceTypeName = type, ResourceEntityId = id, RelationshipName = relation,
        SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = user, SubjectRelationName = string.Empty,
    };

    private AuthenticatedSession Session(Guid organizationId, Guid user) => new()
    {
        AuthenticatedSessionId = Guid.CreateVersion7(), OrganizationId = organizationId, IdentityBindingId = store.Bindings.Single(b => b.AuthorityUserId == user).IdentityBindingId,
        SessionSecretDigest = new byte[32], SessionCreatedOn = clock.GetUtcNow(), SessionExpiresOn = clock.GetUtcNow().AddHours(8), SessionLastSeenOn = clock.GetUtcNow(), SessionIdleTimeoutSeconds = 1800, CreatedByWorkloadName = "test",
    };

    private static VerifiedActor UserActor(Guid user) => new(OwnerIssuer, "user-" + user.ToString("N"), "business-api");

    private string Evidence(Op op, string decision, Guid caseId, Guid organizationId, string statementSha256)
    {
        var now = clock.GetUtcNow();
        var claims = new Dictionary<string, object>
        {
            ["iss"] = PlatformOperatorEvidenceClaims.Issuer,
            ["aud"] = PlatformOperatorEvidenceClaims.Audience,
            ["sub"] = op.KeyId,
            ["jti"] = Guid.NewGuid().ToString("N"),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["nbf"] = now.AddSeconds(-5).ToUnixTimeSeconds(),
            ["exp"] = now.AddMinutes(5).ToUnixTimeSeconds(),
            [PlatformOperatorEvidenceClaims.PlatformOperatorId] = op.Id.ToString("D"),
            [PlatformOperatorEvidenceClaims.Decision] = decision,
            [PlatformOperatorEvidenceClaims.OperationKind] = PlatformOperationKinds.OrganizationOffboarding,
            [PlatformOperatorEvidenceClaims.OperationId] = caseId.ToString("D"),
            [PlatformOperatorEvidenceClaims.OrganizationId] = organizationId.ToString("D"),
            [PlatformOperatorEvidenceClaims.StatementDigest] = statementSha256,
            [PlatformOperatorEvidenceClaims.JustificationDigest] = PlatformOperatorEvidenceVerifier.JustificationSha256(Justification),
        };
        var header = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { alg = "ES256", typ = "JWT", kid = op.KeyId })));
        var body = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(claims)));
        return header + "." + body + "." + Base64Url.EncodeToString(op.Key.SignData(Encoding.ASCII.GetBytes(header + "." + body), HashAlgorithmName.SHA256));
    }

    private Task<OffboardingStatusResponse> RequestAsync(Guid user, string? key = null, string? stepUp = FieldSearchApprovalGate.SyntheticStepUpEvidence) =>
        Service.RequestAsync(UserActor(user), new OffboardingRequestInput(org, Reason, stepUp), key ?? "offboarding-" + Guid.NewGuid().ToString("N"), Guid.CreateVersion7(), Ct);

    private (string Scope, Guid? Form, Guid? Record)? placeHold;

    /// <summary>BL-DOCSEC-01 DS-2a (C-255): the acknowledgement an AuthorizeDisposition carries (null: none).</summary>
    private sealed record Ack(bool? Acknowledge, string? InventorySha256);

    private OffboardingDecisionRequest Input(string decision, string? stage, string? sha = null, string? evidence = null, bool dryRun = false, Guid? job = null, string? manifestSha = null, string? hold = null, Ack? ack = null)
    {
        var evaluating = stage is OffboardingStages.EvaluateHolds or OffboardingStages.ReevaluateHolds;
        var place = stage == OffboardingStages.ReevaluateHolds ? placeHold : null;
        return new(decision, stage, sha, Justification, dryRun ? null : Synthetic, evidence, dryRun, job ?? (stage == OffboardingStages.Export ? exportJob : null),
            manifestSha ?? (stage == OffboardingStages.Export ? Convert.ToHexStringLower(manifest) : null),
            hold ?? (evaluating ? LegalHoldDeterminations.NoHoldsKnown : null), evaluating ? "LEGAL-2026-17" : null, place?.Scope, place?.Form, place?.Record, ack?.Acknowledge, ack?.InventorySha256);
    }

    /// <summary>The console's flow: dry run for the statement, sign it, submit.</summary>
    private async Task<OffboardingDecisionResponse> DecideAsync(Op op, Guid caseId, string decision, string? stage = null, Guid? job = null, string? manifestSha = null, string? hold = null, Ack? ack = null)
    {
        var preview = await Service.DecideAsync(op.Actor, caseId, Input(decision, stage, dryRun: true, job: job, manifestSha: manifestSha, hold: hold, ack: ack), Guid.CreateVersion7(), Ct);
        if (!preview.Eligible)
        {
            throw new AuthorityException(preview.RefusalCode!, 409, false, preview.RefusalDetail);
        }

        var evidence = Evidence(op, decision, caseId, org, preview.StatementSha256);
        return await Service.DecideAsync(op.Actor, caseId, Input(decision, stage, preview.StatementSha256, evidence, job: job, manifestSha: manifestSha, hold: hold, ack: ack), Guid.CreateVersion7(), Ct);
    }

    private async Task StageAsync(Guid caseId, string stage, string? hold = null, Ack? ack = null)
    {
        await DecideAsync(alice, caseId, OffboardingDecisions.Approve, stage, hold: hold, ack: ack);
        if (OffboardingStages.RequiredApprovals(stage) == 2)
        {
            Assert.Equal("StageCompleted", (await DecideAsync(blake, caseId, OffboardingDecisions.Approve, stage, hold: hold, ack: ack)).Outcome);
        }
    }

    /// <summary>The acknowledgement of the case's current binding exclusion inventory.</summary>
    private Ack Acknowledge(Guid caseId) => new(true, Convert.ToHexStringLower(Case(caseId).ExclusionInventorySha256!));

    private void PublishExport(DateTimeOffset authorizedOn, string intent = ExportIntents.FullTenantAuthorized) => store.ExportAuthorizations.Add(new ExportAuthorization
    {
        ExportAuthorizationId = Guid.CreateVersion7(), OrganizationId = org, ExportJobId = exportJob, RequestedByAuthorityUserId = owner, ExportIntentName = intent, ExportFormatName = "JsonArchive",
        ExportScopeKindName = ExportScopeKinds.Organization, AuthorizedOn = authorizedOn, GenerationDeadlineOn = authorizedOn.AddHours(1), PublishedOn = authorizedOn.AddMinutes(5), PublishedManifestSha256 = manifest,
        ArtifactExpiresOn = authorizedOn.AddDays(7), DocumentsIncluded = true, RelatedRecordsIncluded = true,
    });

    private OrganizationOffboardingCase Case(Guid caseId) => store.OffboardingCases.Single(c => c.OrganizationOffboardingCaseId == caseId);

    private OrganizationAuthorizationState State(Guid organizationId) => store.Organizations.Single(o => o.OrganizationId == organizationId);

    private List<AuthorityRelationshipEdge> ActiveEdges(Guid organizationId) => store.Edges.Where(e => e.OrganizationId == organizationId && e.RemovedBySecurityCommandId is null).ToList();

    /// <summary>Request → … → the given state (with an export published after the freeze).</summary>
    private async Task<Guid> AdvanceToAsync(string target, string hold = LegalHoldDeterminations.NoHoldsKnown, Action<ExportAuthorization>? shapeExport = null)
    {
        var caseId = (await RequestAsync(owner)).Case!.CaseId;
        foreach (var (stage, state) in new[]
                 {
                     (OffboardingStages.Verify, OffboardingStates.Verified), (OffboardingStages.Approve, OffboardingStates.Approved), (OffboardingStages.Freeze, OffboardingStates.Frozen),
                     (OffboardingStages.Export, OffboardingStates.Exported), (OffboardingStages.EvaluateHolds, OffboardingStates.HoldsEvaluated), (OffboardingStages.Revoke, OffboardingStates.Revoked),
                 })
        {
            if (Case(caseId).OffboardingStateName == target)
            {
                return caseId;
            }

            if (stage == OffboardingStages.Export)
            {
                clock.Advance(TimeSpan.FromMinutes(1));
                PublishExport(clock.GetUtcNow());
                shapeExport?.Invoke(store.ExportAuthorizations.Single(a => a.ExportJobId == exportJob));
            }

            await StageAsync(caseId, stage, hold);
            Assert.Equal(state, Case(caseId).OffboardingStateName);
        }

        return caseId;
    }

    /// <summary>
    /// A complete report consistent with this world (no registered form record, no Authority disposition): every required category; the
    /// counts the Authority cannot verify (metadata, directory, settings) are the engine's. <paramref name="held"/> retains access requests.
    /// </summary>
    private static List<OffboardingDispositionCategory> Report(int held = 0, int recordsDeleted = 0, string? omit = null) =>
        OffboardingDispositionCategories.Required.Where(c => c != omit).Select(c => c switch
        {
            OffboardingDispositionCategories.DeletedRecords => new OffboardingDispositionCategory(c, recordsDeleted, 0, 0, 0),
            OffboardingDispositionCategories.ImportJobMetadata => new OffboardingDispositionCategory(c, 2, 0, 0, 0),
            OffboardingDispositionCategories.ResolvedAccessRequests => new OffboardingDispositionCategory(c, 1, held, 0, 0),
            OffboardingDispositionCategories.ImmutableSecurityEvidence => new OffboardingDispositionCategory(c, 0, 0, 4, 0),
            OffboardingDispositionCategories.FormDefinitions => new OffboardingDispositionCategory(c, 2, 0, 0, 0),
            OffboardingDispositionCategories.DirectoryPersonalData => new OffboardingDispositionCategory(c, 3, 0, 0, 0),
            OffboardingDispositionCategories.DirectoryIdentifiers => new OffboardingDispositionCategory(c, 0, 0, 3, 0),
            _ => new OffboardingDispositionCategory(c, 0, 0, 0, 0),
        }).ToList();

    private SecurityCommandService Commands => new(store, new NoOpFaultInjector(), clock, StepUp);

    private Task<OperationStatus> SubmitAsync(Guid organizationId, Guid user) =>
        Commands.SubmitAsync(UserActor(user), new SecurityCommandRequest(organizationId, SecurityCommandKind.GrantOrganizationRole, new ResourceRef(ResourceKind.Organization, organizationId), State(organizationId).AuthorizationRevision,
            JsonSerializer.SerializeToElement(new OrganizationRolePayload(member, "organization_owner", "OFFBOARDING_TEST"), CanonicalJson.Options), "test"), "grant-" + Guid.NewGuid().ToString("N"), Guid.CreateVersion7(), Ct);

    private ContentService Content
    {
        get
        {
            var mac = new LocalHmacProvider();
            return new ContentService(store, mac, TestProjection.Verifier(store, ContributorWriteProtocolTests.ThrowingProxy.Create<ISpiceDbProjection>()), new NoOpFaultInjector(), clock, new ShareContributorWriteSwitch(false, testingOverrideAllowed: true));
        }
    }

    // ---- request (business plane) ----

    [Fact]
    public async Task OnlyAnEnabledOwnerWithStepUpRequestsAndARequestChangesNothingElse()
    {
        Assert.Equal(AuthorityErrorCodes.Forbidden, await RefusedAsync(() => RequestAsync(member)));
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => Service.RequestAsync(UserActor(otherOwner), new OffboardingRequestInput(org, Reason, FieldSearchApprovalGate.SyntheticStepUpEvidence), "offboarding-key-0001", Guid.CreateVersion7(), Ct)));
        await Assert.ThrowsAnyAsync<AuthorityException>(() => RequestAsync(owner, stepUp: null));
        Assert.Empty(store.OffboardingCases);

        var edges = ActiveEdges(org).Count;
        var first = await RequestAsync(owner, key: "offboarding-key-0001");
        Assert.Equal(OffboardingStates.Requested, first.Case!.State);
        Assert.Equal(OffboardingStages.Verify, first.Case.NextStage);
        Assert.Equal(edges, ActiveEdges(org).Count);
        Assert.False(State(org).OrganizationWriteFenceEnabled);
        Assert.Equal(5, State(org).AuthorizationRevision);
        Assert.Contains(store.Journal, j => j.OrganizationId == org && j.JournalEventKind == "OffboardingRequested");
        Assert.Contains(store.PlatformJournal, j => j.JournalEventKind == "OffboardingRequested");

        // Idempotent replay of the same key; a second case is refused.
        Assert.Equal(first.Case.CaseId, (await RequestAsync(owner, key: "offboarding-key-0001")).Case!.CaseId);
        Assert.Equal(AuthorityErrorCodes.OffboardingCaseExists, await RefusedAsync(() => RequestAsync(secondOwner)));
        Assert.Single(store.OffboardingCases);
    }

    // ---- PB13-19 two-person destructive stages ----

    [Fact]
    public async Task Pb13Row19DestructiveStagesNeedTwoDistinctOperatorsAndSingleUseEvidence()
    {
        var caseId = (await RequestAsync(owner)).Case!.CaseId;
        await StageAsync(caseId, OffboardingStages.Verify);
        Assert.Equal(OffboardingStates.Verified, Case(caseId).OffboardingStateName);

        // One operator's approval records but does not move the case; the same operator again is refused.
        Assert.Equal("ApprovalRecorded", (await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Approve)).Outcome);
        Assert.Equal(OffboardingStates.Verified, Case(caseId).OffboardingStateName);
        Assert.Equal(AuthorityErrorCodes.OperatorAlreadyApproved, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Approve)));
        Assert.Equal("StageCompleted", (await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.Approve)).Outcome);

        // Freeze: a single approval never sets the fence.
        await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Freeze);
        Assert.False(State(org).OrganizationWriteFenceEnabled);

        // Evidence is single use: a withdrawal replayed with the same evidence is refused.
        var withdrawPreview = await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Withdraw, OffboardingStages.Freeze, dryRun: true), Guid.CreateVersion7(), Ct);
        var withdrawal = Evidence(alice, OffboardingDecisions.Withdraw, caseId, org, withdrawPreview.StatementSha256);
        Assert.Equal("ApprovalWithdrawn", (await Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Withdraw, OffboardingStages.Freeze, withdrawPreview.StatementSha256, withdrawal), Guid.CreateVersion7(), Ct)).Outcome);
        await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Freeze);
        Assert.Equal(AuthorityErrorCodes.OperatorEvidenceReplayed, await RefusedAsync(() => Service.DecideAsync(alice.Actor, caseId, Input(OffboardingDecisions.Withdraw, OffboardingStages.Freeze, withdrawPreview.StatementSha256, withdrawal), Guid.CreateVersion7(), Ct)));

        // An operator who belongs to the organization is never a second approver.
        var insider = Seed("Insider Operator", subject: "insider");
        store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = org, AuthorityUserId = Guid.CreateVersion7(), IdentityIssuerUri = OperatorIssuer, IdentitySubjectIdentifier = "insider", IdentityBindingEnabled = true });
        Assert.Equal(AuthorityErrorCodes.OperatorConflictOfInterest, await RefusedAsync(() => DecideAsync(insider, caseId, OffboardingDecisions.Approve, OffboardingStages.Freeze)));

        // A statement other than the reviewed one is refused.
        var preview = await Service.DecideAsync(blake.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.Freeze, dryRun: true), Guid.CreateVersion7(), Ct);
        var evidence = Evidence(blake, OffboardingDecisions.Approve, caseId, org, preview.StatementSha256);
        Assert.Equal(AuthorityErrorCodes.ApprovalStatementChanged, await RefusedAsync(() => Service.DecideAsync(blake.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.Freeze, new string('0', 64), evidence), Guid.CreateVersion7(), Ct)));
        Assert.False(State(org).OrganizationWriteFenceEnabled);
        // A stage other than the awaited one is refused.
        Assert.Equal(AuthorityErrorCodes.OffboardingStageNotAvailable, await RefusedAsync(() => DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.Revoke)));

        Assert.Equal("StageCompleted", (await Service.DecideAsync(blake.Actor, caseId, Input(OffboardingDecisions.Approve, OffboardingStages.Freeze, preview.StatementSha256, evidence), Guid.CreateVersion7(), Ct)).Outcome);
        Assert.True(State(org).OrganizationWriteFenceEnabled);
        Assert.Equal(caseId, State(org).OrganizationOffboardingCaseId);
        Assert.Equal(2, store.OffboardingApprovals.Count(a => a.OffboardingStageName == OffboardingStages.Freeze && a.ApprovalStateName == OnboardingApprovalStates.Consumed));
        Assert.Contains(store.PlatformJournal, j => j.JournalEventKind == "PlatformOperatorDecisionRefused");
    }

    // ---- PB13-20 write fence ----

    [Fact]
    public async Task Pb13Row20TheFreezeFencesContentAndSecurityCommandsOfThatOrganizationOnly()
    {
        // Before the freeze the fence is not what refuses a write.
        var before = await Assert.ThrowsAnyAsync<Exception>(() => Content.PrepareAsync(UserActor(member), new PrepareContentChangeRequest(org, record, Guid.CreateVersion7(), 5, 0, string.Empty, []), "prepare-before-0001", Guid.CreateVersion7(), Ct));
        Assert.False(before is AuthorityException { ErrorCode: AuthorityErrorCodes.OrganizationWriteFrozen });

        var caseId = await AdvanceToAsync(OffboardingStates.Frozen);
        var revision = State(org).AuthorizationRevision;
        var commands = store.Commands.Count(c => c.CommandStateName != SecurityCommandStates.Rejected);

        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await RefusedAsync(() => SubmitAsync(org, owner)));
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await RefusedAsync(() => Content.PrepareAsync(UserActor(member), new PrepareContentChangeRequest(org, record, Guid.CreateVersion7(), revision, 0, string.Empty, []), "prepare-after-0001", Guid.CreateVersion7(), Ct)));
        // A candidate prepared before the freeze can never commit after it.
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await RefusedAsync(() => Content.CommitAsync(UserActor(member), Guid.CreateVersion7(), new CommitContentChangeRequest(org, record, []), Guid.CreateVersion7(), Ct)));
        Assert.Equal(revision, State(org).AuthorizationRevision);
        Assert.Equal(commands, store.Commands.Count(c => c.CommandStateName != SecurityCommandStates.Rejected));
        Assert.Contains(store.Commands, c => c.OrganizationId == org && c.RejectionReasonCode == AuthorityErrorCodes.OrganizationWriteFrozen); // durable refusal evidence

        // Another organization is untouched by the fence.
        var other = await Assert.ThrowsAnyAsync<Exception>(() => SubmitAsync(otherOrg, otherOwner));
        Assert.False(other is AuthorityException { ErrorCode: AuthorityErrorCodes.OrganizationWriteFrozen });
        Assert.False(State(otherOrg).OrganizationWriteFenceEnabled);
        Assert.Equal(OffboardingStates.Frozen, Case(caseId).OffboardingStateName);
    }

    [Fact]
    public async Task TheExportStageBindsOnlyAPublishedFullTenantExportAuthorizedAfterTheFreeze()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Frozen);
        // Authorized before the freeze: refused.
        PublishExport(Case(caseId).OffboardingFrozenOn!.Value.AddMinutes(-1));
        Assert.Equal(AuthorityErrorCodes.OffboardingExportNotVerified, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Export)));
        store.ExportAuthorizations.Clear();
        // Another intent: refused.
        PublishExport(clock.GetUtcNow().AddMinutes(1), ExportIntents.AuthorizedProjection);
        Assert.Equal(AuthorityErrorCodes.OffboardingExportNotVerified, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Export)));
        store.ExportAuthorizations.Clear();
        // A different manifest digest: refused.
        PublishExport(clock.GetUtcNow().AddMinutes(1));
        Assert.Equal(AuthorityErrorCodes.OffboardingExportNotVerified, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Export, manifestSha: new string('a', 64))));
        Assert.Equal(OffboardingStates.Frozen, Case(caseId).OffboardingStateName);

        // An Organization-scope export that leaves out an active form is refused (C17-M6).
        var form = Guid.CreateVersion7();
        store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = form, ResourceLifecycleState = ResourceLifecycleStates.Active });
        Assert.Equal(AuthorityErrorCodes.OffboardingExportNotVerified, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Export)));
        store.ExportAuthorizations.Single().ExportFormDefinitionIdsJson = $"[\"{form}\"]";
        // A Form-scope export is refused too.
        store.ExportAuthorizations.Single().ExportScopeKindName = ExportScopeKinds.Form;
        Assert.Equal(AuthorityErrorCodes.OffboardingExportNotVerified, await RefusedAsync(() => DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Export)));
        store.ExportAuthorizations.Single().ExportScopeKindName = ExportScopeKinds.Organization;

        // Two distinct operators confirm the export (C17-M6).
        Assert.Equal("ApprovalRecorded", (await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.Export)).Outcome);
        Assert.Equal(OffboardingStates.Frozen, Case(caseId).OffboardingStateName);
        await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.Export);
        Assert.Equal(OffboardingStates.Exported, Case(caseId).OffboardingStateName);
        Assert.Equal(exportJob, Case(caseId).ExportJobId);
    }

    // ---- revocation, PB13-22 and PB13-23 ----

    [Fact]
    public async Task RevocationRemovesEveryRelationshipSessionUnlockAndExportAuthorizationInOneCommand()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        var c = Case(caseId);
        Assert.Empty(ActiveEdges(org));
        Assert.Equal(3, c.RemovedRelationshipCount);
        Assert.Equal(7, State(org).AuthorizationRevision); // the freeze (C17-M2) and the revocation, each an authorization-stream command
        Assert.Single(store.Commands, x => x.CommandKindName == OrganizationOffboardingService.FreezeCommandKind);
        Assert.Single(store.Commands, x => x.CommandKindName == OrganizationOffboardingService.RevokeCommandKind && x.SecurityCommandId == c.RevocationSecurityCommandId);
        Assert.All(store.Sessions.Where(s => s.OrganizationId == org), s => Assert.Equal(SessionRevocationReasons.OrganizationOffboarded, s.SessionRevocationReason));
        Assert.Null(store.Sessions.Single(s => s.OrganizationId == otherOrg).SessionRevokedOn);
        Assert.All(store.RecordUnlocks.Where(u => u.OrganizationId == org), u => Assert.NotNull(u.UnlockRevokedOn));
        Assert.All(store.ExportAuthorizations.Where(e => e.OrganizationId == org && e.ExportAuthorizationId != c.ExportAuthorizationId), e => Assert.Equal(OrganizationOffboardingService.RevocationReason, e.AuthorizationRevocationReasonCode));
        Assert.Null(store.ExportAuthorizations.Single(e => e.ExportAuthorizationId == c.ExportAuthorizationId).AuthorizationRevokedOn); // the bound export stays (m9)
        Assert.Single(ActiveEdges(otherOrg));
        Assert.True(State(org).OrganizationWriteFenceEnabled);
    }

    [Fact]
    public async Task Pb13Row22EveryStageResumesIdempotentlyAfterARestartAndNothingReinstatesAccess()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        var revision = State(org).AuthorizationRevision;
        var journal = store.PlatformJournal.Count;

        // Retrying a completed stage (a lost response) changes nothing.
        Assert.Equal(AuthorityErrorCodes.OffboardingStageNotAvailable, await RefusedAsync(() => DecideAsync(casey, caseId, OffboardingDecisions.Approve, OffboardingStages.Revoke)));
        Assert.Equal(revision, State(org).AuthorizationRevision);

        // Pause, fail and resume never reopen writes or restore relationships.
        await DecideAsync(alice, caseId, OffboardingDecisions.Pause);
        Assert.Equal(OffboardingStates.Paused, Case(caseId).OffboardingStateName);
        await DecideAsync(blake, caseId, OffboardingDecisions.Fail);
        Assert.Equal(OffboardingStates.Revoked, Case(caseId).InterruptedStateName);
        Assert.Equal(AuthorityErrorCodes.OffboardingIrreversible, await RefusedAsync(() => DecideAsync(casey, caseId, OffboardingDecisions.Cancel)));
        await DecideAsync(casey, caseId, OffboardingDecisions.Resume);
        Assert.Equal(OffboardingStates.Revoked, Case(caseId).OffboardingStateName);
        Assert.Empty(ActiveEdges(org));
        Assert.True(State(org).OrganizationWriteFenceEnabled);
        Assert.Equal(revision, State(org).AuthorizationRevision);
        Assert.True(store.PlatformJournal.Count > journal);

        // The owners can no longer withdraw; the disposition report is accepted once and replays idempotently.
        Assert.Equal(AuthorityErrorCodes.OffboardingStageNotAvailable, await RefusedAsync(() => Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct)));
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);
        Assert.Single((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);
        Assert.False((await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, false, Report()), Guid.CreateVersion7(), Ct)).Recorded);
        Assert.True((await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct)).Recorded);
        Assert.True((await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct)).Recorded); // replay
        Assert.Equal(AuthorityErrorCodes.OffboardingDispositionReportInvalid, await RefusedAsync(() => Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report(held: 1)), Guid.CreateVersion7(), Ct)));
        Assert.Equal(OffboardingStates.Disposed, Case(caseId).OffboardingStateName);
        Assert.Empty((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);

        await StageAsync(caseId, OffboardingStages.Complete);
        Assert.Equal(OffboardingStates.Completed, Case(caseId).OffboardingStateName);
        foreach (var decision in new[] { OffboardingDecisions.Pause, OffboardingDecisions.Resume, OffboardingDecisions.Cancel })
        {
            Assert.Equal(AuthorityErrorCodes.OffboardingStageNotAvailable, await RefusedAsync(() => DecideAsync(casey, caseId, decision)));
        }

        Assert.Empty(ActiveEdges(org));
        Assert.True(State(org).OrganizationWriteFenceEnabled);
    }

    [Fact]
    public async Task Pb13Row23StaleStateCannotReenableAccessAndAnAuthorityDbRestoreRegainsTheFenceOnReplay()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Approved);
        var restored = Snapshot(); // AuthorityDb as it was before the freeze
        await StageAsync(caseId, OffboardingStages.Freeze);
        Restore(restored);
        Assert.False(State(org).OrganizationWriteFenceEnabled);

        // The archive holds the freeze: platform decisions fail closed until replay, which re-derives the fence from the case.
        Assert.Equal(AuthorityErrorCodes.PlatformJournalBehindArchive, await RefusedAsync(() => Service.GetDetailAsync(casey.Actor, caseId, Guid.CreateVersion7(), Ct)));
        var replay = await Journal.ReplayAsync("test-operator", Guid.CreateVersion7(), Ct);
        Assert.True(replay.GateOpen);
        Assert.True(State(org).OrganizationWriteFenceEnabled);
        Assert.Equal(OffboardingStates.Frozen, Case(caseId).OffboardingStateName);

        // After revocation a former owner's stale grant (as a restored BusinessDb would present it) is never re-created: the Authority
        // holds no edge and refuses every security command; the former owner keeps only the read of the case.
        PublishExport(clock.GetUtcNow().AddMinutes(1));
        await StageAsync(caseId, OffboardingStages.Export);
        await StageAsync(caseId, OffboardingStages.EvaluateHolds);
        await StageAsync(caseId, OffboardingStages.Revoke);
        Assert.DoesNotContain(ActiveEdges(org), e => e.SubjectEntityId == owner);
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await RefusedAsync(() => SubmitAsync(org, owner)));
        Assert.Equal(AuthorityErrorCodes.Forbidden, await RefusedAsync(() => Service.WithdrawAsync(UserActor(owner), new OffboardingWithdrawInput(org, caseId, Reason, FieldSearchApprovalGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct)));
        var status = await Service.GetStatusAsync(UserActor(owner), new OffboardingStatusQuery(org), Guid.CreateVersion7(), Ct);
        Assert.Equal(OffboardingStates.Revoked, status.Case!.State);
        Assert.False(status.CanRequest);
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => Service.GetStatusAsync(UserActor(member), new OffboardingStatusQuery(org), Guid.CreateVersion7(), Ct)));
    }

    [Fact]
    public async Task WithdrawalAndCancellationAreOnlyPossibleWhileReversible()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Approved);
        var withdrawn = await Service.WithdrawAsync(UserActor(secondOwner), new OffboardingWithdrawInput(org, caseId, "We decided to stay on the platform", FieldSearchApprovalGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct);
        Assert.Equal(OffboardingStates.Withdrawn, withdrawn.Case!.State);
        Assert.True(withdrawn.CanRequest);

        var second = await AdvanceToAsync(OffboardingStates.Frozen);
        Assert.Equal(AuthorityErrorCodes.OffboardingIrreversible, await RefusedAsync(() => Service.WithdrawAsync(UserActor(owner), new OffboardingWithdrawInput(org, second, Reason, FieldSearchApprovalGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct)));
        Assert.Equal("CancelApprovalRecorded", (await DecideAsync(alice, second, OffboardingDecisions.Cancel)).Outcome); // frozen: two operators (m1)
        Assert.True(State(org).OrganizationWriteFenceEnabled);
        Assert.Equal(AuthorityErrorCodes.OperatorAlreadyApproved, await RefusedAsync(() => DecideAsync(alice, second, OffboardingDecisions.Cancel)));
        await DecideAsync(blake, second, OffboardingDecisions.Cancel);
        Assert.Equal(OffboardingStates.Cancelled, Case(second).OffboardingStateName);
        Assert.False(State(org).OrganizationWriteFenceEnabled); // cancelled before revocation: writes reopen
        Assert.Null(State(org).OrganizationOffboardingCaseId);
    }

    // ---- PB13-21, PB13-25, PB13-26 ----

    [Fact]
    public async Task Pb13Row21LegalHoldsRetainDataAndTheReceiptKeepsImmutableEvidence()
    {
        // C17-M5: HoldsPresent is bound to an Authority-held hold (a form hold here), whose snapshot the case records at EvaluateHolds.
        store.RetentionLegalHolds.Add(new RetentionLegalHold
        {
            RetentionLegalHoldId = Guid.CreateVersion7(), OrganizationId = org, HoldScopeName = RetentionLegalHoldScopes.Form, FormDefinitionId = Guid.CreateVersion7(),
            HoldStatusName = RetentionLegalHoldStates.Active, PlacedByAuthorityUserId = owner, HoldPlacedOn = clock.GetUtcNow(),
        });
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, LegalHoldDeterminations.HoldsPresent);
        Assert.Equal((1, RetentionPurgeService.LegalHoldSnapshotDigest(store.RetentionLegalHolds)), (Case(caseId).LegalHoldSnapshotCount!.Value, Case(caseId).LegalHoldSnapshotDigestHex));
        var journal = store.Journal.Count(j => j.OrganizationId == org);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);
        await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report(held: 5)), Guid.CreateVersion7(), Ct);
        Assert.Equal(OffboardingStates.Retained, Case(caseId).OffboardingStateName);
        await StageAsync(caseId, OffboardingStages.Complete);

        var receipt = await Service.GetReceiptAsync(UserActor(owner), new OffboardingReceiptQuery(org, caseId), Guid.CreateVersion7(), Ct);
        Assert.Equal(OffboardingReceiptStatuses.RetainedByLegalHold, receipt.Classes.Single(c => c.ClassName == "Business.ResolvedAccessRequests").Status);
        Assert.Equal(5, receipt.Classes.Single(c => c.ClassName == "Business.ResolvedAccessRequests").RetainedCount);
        Assert.Equal(OffboardingReceiptStatuses.Deleted, receipt.Classes.Single(c => c.ClassName == "Business.ImportJobMetadata").Status);
        Assert.Equal("AuthorityAcceptedPurge", receipt.Classes.Single(c => c.ClassName == "Business.DeletedRecords").EvidenceSource);
        Assert.Equal("BusinessDispositionReport", receipt.Classes.Single(c => c.ClassName == "Business.ImportJobMetadata").EvidenceSource);
        Assert.Contains("\"authority_hold_snapshot_digest_hex\":\"" + Case(caseId).LegalHoldSnapshotDigestHex + "\"", receipt.ReceiptJson, StringComparison.Ordinal);
        Assert.Contains("authority_verification_sha256", receipt.ReceiptJson, StringComparison.Ordinal);
        foreach (var immutable in new[] { "AuthoritySecurityJournal", "IndependentSecurityArchive", "LedgerCheckpointReceipts", "IntegrityAndEncryptionKeyVersions", "AuthorityContentManifestsAndLeafDigests" })
        {
            Assert.Equal(OffboardingReceiptStatuses.RetainedByImmutableAuditPolicy, receipt.Classes.Single(c => c.ClassName == immutable).Status);
        }

        // C17-M4: the business audit projection is not immutable evidence; every offboarding-only class is reported from the engine with
        // what it leaves behind; the case owners' identity bindings stay for receipt access until the export expires.
        Assert.Equal(OffboardingReceiptStatuses.ExceptionRequiresManualReview, receipt.Classes.Single(c => c.ClassName == "Business.AuditEventsProjection").Status);
        foreach (var disposed in new[] { "FormDefinitions", "OrganizationSettings", "RetentionPoliciesAndReleasedHolds", "MigrationImportJobs", "ImportedRecordProvenance", "DirectoryPersonalData" })
        {
            Assert.Equal(OffboardingReceiptStatuses.Deleted, receipt.Classes.Single(c => c.ClassName == "Business." + disposed).Status);
        }

        var identifiers = receipt.Classes.Single(c => c.ClassName == "Business.DirectoryIdentifiers");
        Assert.Equal((OffboardingReceiptStatuses.RetainedByImmutableAuditPolicy, 3, "USER_IDS_AND_SIGN_IN_SUBJECTS_KEPT_FOR_EVIDENCE_AND_RECEIPT_ACCESS"), (identifiers.Status, identifiers.RetainedCount!.Value, identifiers.NoteCode));
        Assert.Equal("NAMES_EMAIL_ADDRESSES_PREFERENCES_MEMBERSHIPS_AND_TEAMS", receipt.Classes.Single(c => c.ClassName == "Business.DirectoryPersonalData").NoteCode);
        var bindings = receipt.Classes.Single(c => c.ClassName == "AuthorityIdentityBindings");
        Assert.Equal((OffboardingReceiptStatuses.ExceptionRequiresManualReview, Case(caseId).ExportArtifactExpiresOn, "KEPT_FOR_CASE_OWNERS_RECEIPT_ACCESS_UNTIL_EXPIRY"), (bindings.Status, bindings.ScheduledDeletionOn, bindings.NoteCode));
        Assert.DoesNotContain(receipt.Classes, c => c.ClassName is "Business.SavedSearches" or "Business.OrganizationDirectory");
        var backups = receipt.Classes.Single(c => c.ClassName == "ProviderBackups");
        Assert.Equal(OffboardingReceiptStatuses.ProviderBackupPendingExpiry, backups.Status);
        Assert.Equal(Case(caseId).DispositionReportedOn!.Value.AddDays(35), backups.ScheduledDeletionOn);
        Assert.Equal(OffboardingReceiptStatuses.ScheduledForDeletion, receipt.Classes.Single(c => c.ClassName == "PortableExportPackage").Status);
        Assert.All(receipt.Classes, c => Assert.Contains(c.Status, OffboardingReceiptStatuses.All));
        Assert.Equal(2, receipt.Attestations.Count);
        Assert.Equal(receipt.ReceiptSha256, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(receipt.ReceiptJson))));
        Assert.True(store.Journal.Count(j => j.OrganizationId == org) > journal); // the security evidence only grows
        Assert.Contains(store.PlatformJournal, j => j.JournalEventKind == "OffboardingCompleteCompleted" && j.JournalEventBodyJson.Contains(receipt.ReceiptSha256, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Pb13Row25OffboardingNeverDeletesKeysAndOtherOrganizationsStayVerifiable()
    {
        var keys = JsonSerializer.Serialize(store.Keys);
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);
        await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);
        await StageAsync(caseId, OffboardingStages.Complete);

        Assert.Equal(keys, JsonSerializer.Serialize(store.Keys)); // no key row removed, paused or changed (shared and historical keys)
        Assert.Contains("KEYS_NEVER_DELETED_BY_OFFBOARDING", Case(caseId).ReceiptJson, StringComparison.Ordinal);
        Assert.False(State(otherOrg).OrganizationWriteFenceEnabled);
        Assert.Equal(2, State(otherOrg).AuthorizationRevision);
        Assert.Single(ActiveEdges(otherOrg));
        var other = await Assert.ThrowsAnyAsync<Exception>(() => SubmitAsync(otherOrg, otherOwner));
        Assert.False(other is AuthorityException { ErrorCode: AuthorityErrorCodes.OrganizationWriteFrozen });
    }

    [Fact]
    public async Task Pb13Row26UnauthorizedReceiptReadsAreDeniedAndRecorded()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);
        await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);
        await StageAsync(caseId, OffboardingStages.Complete);

        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => Service.GetReceiptAsync(UserActor(member), new OffboardingReceiptQuery(org, caseId), Guid.CreateVersion7(), Ct)));
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => Service.GetReceiptAsync(UserActor(otherOwner), new OffboardingReceiptQuery(org, caseId), Guid.CreateVersion7(), Ct)));
        Assert.Equal(2, store.Journal.Count(j => j.OrganizationId == org && j.JournalEventKind == "OffboardingReceiptAccessDenied"));
        Assert.Contains(alerts.Raised, a => a.AlertKind == "OffboardingReceiptAccessDenied");

        // An owner named on the case reads it after revocation (no role left); the read is recorded too.
        var receipt = await Service.GetReceiptAsync(UserActor(secondOwner), new OffboardingReceiptQuery(org, caseId), Guid.CreateVersion7(), Ct);
        Assert.Equal(caseId, receipt.CaseId);
        Assert.Single(store.Journal, j => j.OrganizationId == org && j.JournalEventKind == "OffboardingReceiptRead");
        Assert.DoesNotContain(Reason, receipt.ReceiptJson, StringComparison.Ordinal); // no free text beyond identifiers and statuses
    }

    [Fact]
    public async Task C17TheRetentionEngineAcceptsTheCaseOnlyAfterTwoOperatorsAuthorizedDisposition()
    {
        // C17 integration: the offboarding case id is the engine's disposition operation; the Authority accepts it as the Approved
        // OrganizationOffboarding authorization only in the disposition-authorized stage of the same organization.
        // (The accepted purge itself, which verifies the record's content, is in OffboardingRetentionReconciliationTests.)
        var retention = Retention;
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = org, ResourceTypeName = ResourceTypeNames.FormRecord, ResourceEntityId = record, ResourceRegisteredOn = clock.GetUtcNow() });
        store.Heads.Add(new Domain.Features.Content.RecordContentHead { RecordContentHeadId = Guid.CreateVersion7(), OrganizationId = org, FormRecordId = record, CommittedContentRevision = 3, CommittedOperationId = Guid.CreateVersion7(), CommittedManifestRoot = new byte[32], ContentHeadModifiedOn = clock.GetUtcNow() });
        State(org).ProjectionAppliedRevision = State(org).AuthorizationRevision;
        State(org).ProjectionZedToken = "zed-offboarding";
        State(otherOrg).ProjectionZedToken = "zed-other";
        Task Purge(Guid id) => retention.PurgeRecordContentAsync(id, new PurgeRecordContentRequest(org, record, RetentionAuthorizedCategories.DeletedRecords, Guid.CreateVersion7(), []), Guid.CreateVersion7(), Ct);

        // Revoked but disposition not authorized (one of two operators): not an authorization, nothing disposed (review M1: a case id that
        // does not await its disposition is refused, never answered from a stored row).
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => retention.GetAsync(org, caseId, Ct)));
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => Purge(caseId)));
        await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition);
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => retention.GetAsync(org, caseId, Ct)));
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => Purge(caseId)));
        Assert.Empty(store.RetentionAuthorizations);

        // A retention-policy authorization approved before the freeze no longer disposes anything in the frozen organization.
        var policy = new RetentionPurgeAuthorization
        {
            RetentionPurgeAuthorizationId = Guid.CreateVersion7(), OrganizationId = org, DispositionBasisName = RetentionDispositionBasisNames.RetentionPolicy,
            AuthorizationStatusName = RetentionPurgeAuthorizationStates.Approved, AuthorizationScopeDigestHex = new string('a', 64), ProposedByAuthorityUserId = owner,
            DecidedByAuthorityUserId = secondOwner, AuthorizationProposedOn = clock.GetUtcNow(), AuthorizationDecidedOn = clock.GetUtcNow(), AuthorizationExpiresOn = clock.GetUtcNow().AddDays(1),
            AuthorizationModifiedOn = clock.GetUtcNow(),
        };
        store.RetentionAuthorizations.Add(policy);
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await RefusedAsync(() => Purge(policy.RetentionPurgeAuthorizationId)));
        store.RetentionAuthorizations.Remove(policy);

        // The second distinct operator completes the stage: the case is the Approved OrganizationOffboarding authorization of this organization only.
        Assert.Equal("StageCompleted", (await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition)).Outcome);
        var state = await retention.GetAsync(org, caseId, Ct);
        Assert.Equal((RetentionPurgeAuthorizationStates.Approved, RetentionDispositionBasisNames.OrganizationOffboarding, owner, blake.Id),
            (state.AuthorizationStatus, state.DispositionBasis, state.ProposedByAuthorityUserId, state.DecidedByPlatformOperatorId!.Value));
        Assert.Null(state.DecidedByAuthorityUserId); // C17 re-review m10: an operator id is never stored as an Authority user id
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => retention.GetAsync(otherOrg, caseId, Ct)));
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => retention.PurgeRecordContentAsync(caseId, new PurgeRecordContentRequest(otherOrg, record, RetentionAuthorizedCategories.DeletedRecords, Guid.CreateVersion7(), []), Guid.CreateVersion7(), Ct)));
        Assert.Equal((RetentionScopeKinds.Organization, RetentionAuthorizedCategories.All.Count), (state.ScopeKind, state.CategoryNames.Count)); // the whole organization, every category
        Assert.Empty(await retention.GetActiveLegalHoldsAsync(org, caseId, Ct)); // the worker reads the Authority-held holds under the case

        // Once the disposition is reported the case no longer authorizes anything.
        store.Resources.RemoveAll(r => r.ResourceEntityId == record); // no registered record left to account for in the report
        await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => retention.DisposeFieldHistoryAsync(caseId, new DisposeFieldHistoryRequest(org, record, Guid.CreateVersion7()), Guid.CreateVersion7(), Ct)));
    }

    [Fact]
    public async Task C17ChallengedRecordsTheGovernanceExportExcludedAreListedForManualReview()
    {
        // Two records with accepted content that the governance export excluded (challenge-locked when it was authorized).
        Challenged(RegisterRecordWithContent());
        Challenged(RegisterRecordWithContent());
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, shapeExport: e => e.ExcludedChallengedRecordCount = 2);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        store.Resources.RemoveAll(r => r.ResourceTypeName == ResourceTypeNames.FormRecord); // purged under the case
        await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);
        await StageAsync(caseId, OffboardingStages.Complete);

        var receipt = await Service.GetReceiptAsync(UserActor(owner), new OffboardingReceiptQuery(org, caseId), Guid.CreateVersion7(), Ct);
        var excluded = receipt.Classes.Single(c => c.ClassName == "GovernanceExportExcludedChallengedRecords");
        Assert.Equal((OffboardingReceiptStatuses.ExceptionRequiresManualReview, 2, "CHALLENGED_RECORDS_EXCLUDED_FROM_EXPORT"), (excluded.Status, excluded.RetainedCount!.Value, excluded.NoteCode));
    }

    [Fact]
    public async Task DS2aProtectedDocumentsTheGovernanceExportWithheldAreListedAndTheReceiptIsNeverFullFidelity()
    {
        // BL-DOCSEC-01 DS-2a (OD-DS-11c): the export the Authority published withheld two Protected document versions.
        var first = RegisterRecordWithContent();
        var second = RegisterRecordWithContent();
        var withheld = new List<EnterpriseForms.Integrity.Exports.ExportManifestWithheldDocumentV1>
        {
            new(first, Guid.CreateVersion7(), 1, "Protected", 2, "DOCUMENT_PIN_REQUIRED"),
            new(second, Guid.CreateVersion7(), 3, "Protected", 1, "DOCUMENT_PIN_REQUIRED"),
        };
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, shapeExport: e => ShapePartial(e, withheld, first, second));
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition, ack: Acknowledge(caseId));
        store.Resources.RemoveAll(r => r.ResourceTypeName == ResourceTypeNames.FormRecord); // purged under the case
        await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);
        await StageAsync(caseId, OffboardingStages.Complete);

        var receipt = await Service.GetReceiptAsync(UserActor(owner), new OffboardingReceiptQuery(org, caseId), Guid.CreateVersion7(), Ct);
        var listed = receipt.Classes.Single(c => c.ClassName == "GovernanceExportWithheldProtectedDocuments");
        Assert.Equal((OffboardingReceiptStatuses.ExceptionRequiresManualReview, 2, "PROTECTED_DOCUMENTS_WITHHELD_FROM_EXPORT"), (listed.Status, listed.RetainedCount!.Value, listed.NoteCode));
        using var json = System.Text.Json.JsonDocument.Parse(receipt.ReceiptJson);
        var export = json.RootElement.GetProperty("export");
        Assert.Equal("PartialDocumentsWithheld", export.GetProperty("document_fidelity").GetString());
        Assert.Equal(2, export.GetProperty("withheld_document_count").GetInt32());
        var documents = export.GetProperty("withheld_documents").EnumerateArray().ToList();
        // Review minor 2: listed from the stored inventory (sorted by record, attachment and version).
        Assert.Equal(withheld.OrderBy(w => w.FormRecordId).ThenBy(w => w.FileAttachmentId).Select(w => w.FileAttachmentId), documents.Select(d => d.GetProperty("file_attachment_id").GetGuid()));
        Assert.All(documents, d => Assert.Equal("Protected", d.GetProperty("document_security_level").GetString()));
        Assert.DoesNotContain("FullFidelity", receipt.ReceiptJson, StringComparison.Ordinal);
        // C-255: the receipt names the partial fidelity, the bound inventory digest and how the destruction was acknowledged.
        Assert.Equal("Partial", export.GetProperty("export_fidelity").GetString());
        Assert.False(export.GetProperty("full_fidelity_preservation").GetBoolean());
        Assert.Equal(Convert.ToHexStringLower(Case(caseId).ExclusionInventorySha256!), export.GetProperty("exclusion_inventory_sha256").GetString());
        Assert.Equal("AcknowledgedByTwoOperators", export.GetProperty("destruction_acknowledgement").GetString());
    }

    [Fact]
    public async Task DS2aAFullFidelityReceiptNamesItsVerifiedFidelityAndNoAcknowledgement()
    {
        // Review minors 2/3: the receipt's export block is derived from the stored binding inventory and the bound approvals (not the export row).
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);
        await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);
        await StageAsync(caseId, OffboardingStages.Complete);

        var receipt = await Service.GetReceiptAsync(UserActor(owner), new OffboardingReceiptQuery(org, caseId), Guid.CreateVersion7(), Ct);
        using var json = System.Text.Json.JsonDocument.Parse(receipt.ReceiptJson);
        var export = json.RootElement.GetProperty("export");
        Assert.Equal(("Full", true, OffboardingExclusionInventory.RetainedVersionsAuthorityVerified, 0, "NotRequired"),
            (export.GetProperty("export_fidelity").GetString(), export.GetProperty("full_fidelity_preservation").GetBoolean(), export.GetProperty("retained_version_evidence").GetString(),
             export.GetProperty("destroyed_without_transfer_count").GetInt32(), export.GetProperty("destruction_acknowledgement").GetString()));
        Assert.Equal(Convert.ToHexStringLower(Case(caseId).ExclusionInventorySha256!), export.GetProperty("exclusion_inventory_sha256").GetString());
        Assert.DoesNotContain(receipt.Classes, c => c.ClassName == "GovernanceExportWithheldProtectedDocuments");
    }

    // ---- C17 fix round 2: M3, M5 ----

    private RetentionLegalHold Hold(string scope, Guid? form = null, Guid? recordId = null) => new()
    {
        RetentionLegalHoldId = Guid.CreateVersion7(), OrganizationId = org, HoldScopeName = scope, FormDefinitionId = form, FormRecordId = recordId,
        HoldStatusName = RetentionLegalHoldStates.Active, PlacedByAuthorityUserId = owner, HoldPlacedOn = clock.GetUtcNow(),
    };

    [Fact]
    public async Task C17M3AReportTheAuthorityCannotVerifyFailsTheCaseForManualReviewAndIsNeverDisposed()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);

        // A registered record the report does not account for, and a deletion the Authority never accepted.
        var form = Guid.CreateVersion7();
        store.Resources.Add(new AuthorityResource
        {
            AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = org, ResourceTypeName = ResourceTypeNames.FormRecord, ResourceEntityId = record, ParentResourceEntityId = form,
            ResourceLifecycleState = ResourceLifecycleStates.Active, ResourceRegisteredOn = clock.GetUtcNow(),
        });
        store.Heads.Add(new Domain.Features.Content.RecordContentHead
        {
            RecordContentHeadId = Guid.CreateVersion7(), OrganizationId = org, FormRecordId = record, CommittedContentRevision = 2, CommittedOperationId = Guid.CreateVersion7(),
            CommittedManifestRoot = new byte[32], ContentHeadModifiedOn = clock.GetUtcNow(),
        });
        var rejected = await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report(recordsDeleted: 1)), Guid.CreateVersion7(), Ct);
        Assert.Equal((OffboardingStates.Failed, false), (rejected.State, rejected.Recorded));
        var failed = Case(caseId);
        Assert.Equal((null, "DISPOSITION_REPORT_MISMATCH", OffboardingStates.Revoked), (failed.DispositionReportJson, failed.LastFailureCode, failed.InterruptedStateName));
        Assert.Contains("RECORDS_DELETED_COUNT_MISMATCH", failed.DispositionVerificationJson, StringComparison.Ordinal);
        Assert.Contains("RECORDS_REMAINING_COUNT_MISMATCH", failed.DispositionVerificationJson, StringComparison.Ordinal);
        Assert.Contains(alerts.Raised, a => a.AlertKind == "OffboardingDispositionReportRejected");
        Assert.Contains(store.PlatformJournal, j => j.JournalEventKind == "OffboardingDispositionReportRejected");
        Assert.Empty((await Service.GetPendingDispositionsAsync(new OffboardingDispositionPendingQuery(null), Guid.CreateVersion7(), Ct)).Items);
        Assert.True(State(org).OrganizationWriteFenceEnabled); // failing never reopens anything

        // After manual review an operator resumes it; a report missing a required category fails it again.
        await DecideAsync(alice, caseId, OffboardingDecisions.Resume);
        store.Resources.RemoveAll(r => r.ResourceEntityId == record);
        store.Heads.RemoveAll(h => h.FormRecordId == record);
        var missing = await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report(omit: OffboardingDispositionCategories.FormDefinitions)), Guid.CreateVersion7(), Ct);
        Assert.Equal(OffboardingStates.Failed, missing.State);
        Assert.Contains("CATEGORY_MISSING:FormDefinitions", Case(caseId).DispositionVerificationJson, StringComparison.Ordinal);

        // A complete report that matches the Authority's facts is accepted.
        await DecideAsync(blake, caseId, OffboardingDecisions.Resume);
        var accepted = await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);
        Assert.Equal((OffboardingStates.Disposed, true), (accepted.State, accepted.Recorded));
        Assert.Contains("\"mismatches\":[]", Case(caseId).DispositionVerificationJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task C17M5TheHoldDeterminationIsBoundToTheAuthorityHoldsAndAChangedSnapshotStopsTheDisposition()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Exported);
        store.RetentionLegalHolds.Add(Hold(RetentionLegalHoldScopes.Record, recordId: record));

        // An Active Authority hold cannot be evaluated as NoHoldsKnown (and HoldsPresent needs one): the determination matches the holds.
        Assert.Equal(AuthorityErrorCodes.OffboardingLegalHoldsMismatch, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.EvaluateHolds)));
        await StageAsync(caseId, OffboardingStages.EvaluateHolds, LegalHoldDeterminations.HoldsPresent);
        Assert.Equal((1, RetentionPurgeService.LegalHoldSnapshotDigest(store.RetentionLegalHolds)), (Case(caseId).LegalHoldSnapshotCount!.Value, Case(caseId).LegalHoldSnapshotDigestHex));
        await StageAsync(caseId, OffboardingStages.Revoke);

        // A hold placed after the evaluation changes the snapshot: the disposition is not authorized against holds nobody evaluated.
        var later = Hold(RetentionLegalHoldScopes.Organization);
        store.RetentionLegalHolds.Add(later);
        Assert.Equal(AuthorityErrorCodes.OffboardingLegalHoldsMismatch, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.AuthorizeDisposition)));
        State(org).ProjectionAppliedRevision = State(org).AuthorizationRevision;
        State(org).ProjectionZedToken = "zed-offboarding";
        Assert.Equal(RetentionErrorCodes.AuthorizationConflict, await RefusedAsync(() => Retention
            .PurgeRecordContentAsync(caseId, new PurgeRecordContentRequest(org, record, RetentionAuthorizedCategories.DeletedRecords, Guid.CreateVersion7(), []), Guid.CreateVersion7(), Ct)));
        store.RetentionLegalHolds.Remove(later);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);

        // A hold that disappears before the report (released outside the case procedure) fails the case for manual review.
        store.RetentionLegalHolds.Single().HoldStatusName = RetentionLegalHoldStates.Released;
        var report = await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);
        Assert.Equal(OffboardingStates.Failed, report.State);
        Assert.Contains("LEGAL_HOLDS_CHANGED_SINCE_EVALUATION", Case(caseId).DispositionVerificationJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task C17M3NothingIsReportedDeletedUnderAnOrganizationHold()
    {
        store.RetentionLegalHolds.Add(Hold(RetentionLegalHoldScopes.Organization));
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, LegalHoldDeterminations.HoldsPresent);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);
        Assert.Equal(OffboardingStates.Failed, (await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct)).State);
        Assert.Contains("DELETED_UNDER_ORGANIZATION_HOLD", Case(caseId).DispositionVerificationJson, StringComparison.Ordinal);
    }

    // ---- C17 re-review: R-2, R-3, R-4 ----

    [Fact]
    public async Task C17R2NothingButTheEvidenceClassesIsKeptUnderTheImmutablePolicyAndAnyKeptClassMakesTheCaseRetained()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);

        // Records, attachment versions or histories reported under the immutable-evidence policy are a mismatch (the engine never does that).
        var report = Report().Select(c => c.CategoryName == OffboardingDispositionCategories.SoftDeletedAttachmentVersions ? c with { RetainedByImmutableAuditPolicyCount = 3 } : c).ToList();
        Assert.Equal(OffboardingStates.Failed, (await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, report), Guid.CreateVersion7(), Ct)).State);
        Assert.Contains("IMMUTABLE_POLICY_NOT_APPLICABLE:SoftDeletedAttachmentVersions", Case(caseId).DispositionVerificationJson, StringComparison.Ordinal);

        // Another class kept under that policy (outside the immutable evidence and the users' identifiers) keeps the case Retained.
        await DecideAsync(alice, caseId, OffboardingDecisions.Resume);
        var kept = Report().Select(c => c.CategoryName == OffboardingDispositionCategories.ExportJobMetadata ? c with { RetainedByImmutableAuditPolicyCount = 1 } : c).ToList();
        Assert.Equal(OffboardingStates.Retained, (await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, kept), Guid.CreateVersion7(), Ct)).State);
    }

    [Fact]
    public async Task C17R3ARegistrationWithoutContentIsListedByTheAuthorityInsteadOfFailingTheCase()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);
        store.Resources.Add(new AuthorityResource
        {
            AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = org, ResourceTypeName = ResourceTypeNames.FormRecord, ResourceEntityId = record, ParentResourceEntityId = Guid.CreateVersion7(),
            ResourceLifecycleState = ResourceLifecycleStates.Registered, ResourceRegisteredOn = clock.GetUtcNow(),
        });

        // The interrupted creation left no business row: the report does not mention it, and it is accepted.
        Assert.Equal(OffboardingStates.Disposed, (await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct)).State);
        Assert.Contains("\"registrations_without_content_count\":1", Case(caseId).DispositionVerificationJson, StringComparison.Ordinal);
        await StageAsync(caseId, OffboardingStages.Complete);
        var receipt = await Service.GetReceiptAsync(UserActor(owner), new OffboardingReceiptQuery(org, caseId), Guid.CreateVersion7(), Ct);
        var listed = receipt.Classes.Single(c => c.ClassName == "AuthorityRegistrationsWithoutContent");
        Assert.Equal((OffboardingReceiptStatuses.ExceptionRequiresManualReview, 1), (listed.Status, listed.RetainedCount!.Value));
    }

    [Fact]
    public async Task C17R4OperatorsReEvaluateChangedHoldsAndCanPlaceAHoldAfterRevocation()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.HoldsEvaluated);

        // A hold placed after the evaluation stops the revocation until two operators re-evaluate the holds.
        store.RetentionLegalHolds.Add(Hold(RetentionLegalHoldScopes.Form, form: Guid.CreateVersion7()));
        Assert.Equal(AuthorityErrorCodes.OffboardingLegalHoldsMismatch, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.Revoke)));
        Assert.Equal(AuthorityErrorCodes.OffboardingLegalHoldsMismatch, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.ReevaluateHolds))); // the determination must match
        await StageAsync(caseId, OffboardingStages.ReevaluateHolds, LegalHoldDeterminations.HoldsPresent);
        Assert.Equal((OffboardingStates.HoldsEvaluated, 1), (Case(caseId).OffboardingStateName, Case(caseId).LegalHoldSnapshotCount!.Value));
        Assert.NotNull(Case(caseId).LegalHoldsReevaluatedOn);
        await StageAsync(caseId, OffboardingStages.Revoke);

        // After revocation no organization user can place a hold: two operators place one while re-evaluating (one operator alone does not).
        var recordHold = Guid.CreateVersion7();
        store.Resources.Add(new AuthorityResource
        {
            AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = org, ResourceTypeName = ResourceTypeNames.FormRecord, ResourceEntityId = recordHold, ResourceLifecycleState = ResourceLifecycleStates.Active,
            ResourceRegisteredOn = clock.GetUtcNow(),
        });
        placeHold = (RetentionLegalHoldScopes.Record, null, recordHold);
        Assert.Equal("ApprovalRecorded", (await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.ReevaluateHolds, hold: LegalHoldDeterminations.HoldsPresent)).Outcome);
        Assert.Single(store.RetentionLegalHolds);
        Assert.Equal("StageCompleted", (await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.ReevaluateHolds, hold: LegalHoldDeterminations.HoldsPresent)).Outcome);
        var placed = store.RetentionLegalHolds.Single(h => h.FormRecordId == recordHold);
        Assert.Null(placed.PlacedByAuthorityUserId);
        Assert.Equal(blake.Id, placed.PlacedByPlatformOperatorId);
        Assert.Equal((2, RetentionPurgeService.LegalHoldSnapshotDigest(store.RetentionLegalHolds)), (Case(caseId).LegalHoldSnapshotCount!.Value, Case(caseId).LegalHoldSnapshotDigestHex));
        Assert.Contains(store.Journal, j => j.OrganizationId == org && j.JournalEventKind == RetentionPurgeService.LegalHoldPlacedKind && j.JournalEventBodyJson.Contains(blake.Id.ToString("D"), StringComparison.Ordinal));
        Assert.Equal(OffboardingStates.Revoked, Case(caseId).OffboardingStateName);
        placeHold = null;

        // The disposition is authorized against the new snapshot; once reported, the holds can no longer be re-evaluated.
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);
        await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report()), Guid.CreateVersion7(), Ct);
        Assert.Equal(AuthorityErrorCodes.OffboardingStageNotAvailable, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.ReevaluateHolds, LegalHoldDeterminations.HoldsPresent)));
    }

    // ---- C17 re-review 2: N-1, N-2, N-3 ----

    [Fact]
    public async Task C17N1AHoldLostInARestoreCannotBeReEvaluatedAway()
    {
        var hold = Hold(RetentionLegalHoldScopes.Record, recordId: record);
        store.RetentionLegalHolds.Add(hold);
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked, LegalHoldDeterminations.HoldsPresent);
        Assert.Contains(hold.RetentionLegalHoldId.ToString("D"), Case(caseId).LegalHoldSnapshotHoldIdsJson, StringComparison.Ordinal);

        // AuthorityDb restored to before the hold (holds are not replayed): the case still binds it, the organization no longer has it.
        store.RetentionLegalHolds.Remove(hold);
        Assert.Equal(AuthorityErrorCodes.OffboardingLegalHoldsMismatch, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.AuthorizeDisposition)));

        // Two operators cannot bind a smaller snapshot without it, even while placing another hold: the case needs manual review.
        Assert.Equal(AuthorityErrorCodes.OffboardingLegalHoldsMismatch, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.ReevaluateHolds)));
        placeHold = (RetentionLegalHoldScopes.Organization, null, null);
        Assert.Equal(AuthorityErrorCodes.OffboardingLegalHoldsMismatch, await RefusedAsync(() => StageAsync(caseId, OffboardingStages.ReevaluateHolds, LegalHoldDeterminations.HoldsPresent)));
        placeHold = null;
        Assert.Equal(1, Case(caseId).LegalHoldSnapshotCount);
        Assert.Null(Case(caseId).DispositionAuthorizedOn);
    }

    [Fact]
    public async Task C17N2AHoldPlacedAfterADisposalDoesNotTurnThatDisposalIntoAViolation()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);
        var form = Guid.CreateVersion7();
        store.Resources.Add(new AuthorityResource
        {
            AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = org, ResourceTypeName = ResourceTypeNames.FormRecord, ResourceEntityId = record, ParentResourceEntityId = form,
            ResourceLifecycleState = ResourceLifecycleStates.Active, ResourceRegisteredOn = clock.GetUtcNow(),
        });

        // The record was purged under the case; a Form hold on its form is placed by the operators afterwards.
        store.RecordContentDispositions.Add(new RecordContentDisposition
        {
            RecordContentDispositionId = Guid.CreateVersion7(), OrganizationId = org, FormRecordId = record, DispositionKindName = RecordContentDispositionKinds.RecordPurged,
            DisposedBeforeContentRevision = 3, RetentionPurgeAuthorizationId = caseId, ContentDisposedOn = clock.GetUtcNow(),
        });
        clock.Advance(TimeSpan.FromMinutes(5));
        store.Resources.Add(new AuthorityResource
        {
            AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = form, ResourceLifecycleState = ResourceLifecycleStates.Active,
            ResourceRegisteredOn = clock.GetUtcNow(),
        });
        placeHold = (RetentionLegalHoldScopes.Form, form, null);
        await StageAsync(caseId, OffboardingStages.ReevaluateHolds, LegalHoldDeterminations.HoldsPresent);
        placeHold = null;
        // C-255: the re-evaluation invalidated the disposition evidence (it bound the previous holds); two operators authorize again.
        Assert.Equal(OffboardingEvidenceInvalidationCodes.LegalHoldsReevaluated, Case(caseId).DispositionEvidenceInvalidationCode);
        Assert.Equal(AuthorityErrorCodes.OffboardingStageNotAvailable, await RefusedAsync(() => Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report(recordsDeleted: 1)), Guid.CreateVersion7(), Ct)));
        await StageAsync(caseId, OffboardingStages.AuthorizeDisposition);

        var report = await Service.ReportDispositionAsync(caseId, new OffboardingDispositionReportInput(org, true, Report(recordsDeleted: 1)), Guid.CreateVersion7(), Ct);
        Assert.NotEqual(OffboardingStates.Failed, report.State);
        Assert.DoesNotContain("HELD_RECORD_DISPOSED", Case(caseId).DispositionVerificationJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task C17N3AnApprovalGivenBeforeAReEvaluationDoesNotCountAfterIt()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        Assert.Equal("ApprovalRecorded", (await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition)).Outcome);

        // The holds change and are re-evaluated: Alice's open approval of the old snapshot is closed.
        store.RetentionLegalHolds.Add(Hold(RetentionLegalHoldScopes.Form, form: Guid.CreateVersion7()));
        await DecideAsync(casey, caseId, OffboardingDecisions.Approve, OffboardingStages.ReevaluateHolds, hold: LegalHoldDeterminations.HoldsPresent);
        await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.ReevaluateHolds, hold: LegalHoldDeterminations.HoldsPresent);
        Assert.Equal(OnboardingApprovalStates.Invalidated, store.OffboardingApprovals.Single(a => a.OffboardingStageName == OffboardingStages.AuthorizeDisposition && a.PlatformOperatorId == alice.Id).ApprovalStateName);

        // Blake's approval alone does not authorize the disposition; a fresh second approval against the new snapshot does.
        Assert.Equal("ApprovalRecorded", (await DecideAsync(blake, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition)).Outcome);
        Assert.Null(Case(caseId).DispositionAuthorizedOn);
        Assert.Equal("StageCompleted", (await DecideAsync(alice, caseId, OffboardingDecisions.Approve, OffboardingStages.AuthorizeDisposition)).Outcome);
        Assert.NotNull(Case(caseId).DispositionAuthorizedOn);
    }

    // ---- C17 review: B1, M1, M2, M9 ----

    private DataGovernanceGrant Grant(string status, Guid? executedExport = null) => new()
    {
        DataGovernanceGrantId = Guid.CreateVersion7(), OrganizationId = org, ExportIntentName = ExportIntents.MigrationPackage, GrantScopeKindName = DataGovernanceGrantScopeKinds.Organization,
        GrantRequestReason = "Migrate the organization to another tenant", RequestedByUserId = owner, GrantRequestedOn = clock.GetUtcNow(), GrantExpiresOn = clock.GetUtcNow().AddHours(24),
        GrantStatusName = status, ApprovedByUserId = status == DataGovernanceGrantStatuses.Requested ? null : secondOwner, GrantDecidedOn = status == DataGovernanceGrantStatuses.Requested ? null : clock.GetUtcNow(),
        ExecutedExportAuthorizationId = executedExport, ExecutedExportJobId = executedExport is null ? null : Guid.CreateVersion7(), GrantExecutedOn = executedExport is null ? null : clock.GetUtcNow(),
    };

    [Fact]
    public async Task C17B1RevocationEndsEveryGrantKindAndOnlyCaseOwnersMaySignInAfterwards()
    {
        var requested = Grant(DataGovernanceGrantStatuses.Requested);
        var approved = Grant(DataGovernanceGrantStatuses.Approved);
        store.DataGovernanceGrants.AddRange([requested, approved]);
        var import = new Domain.Features.Imports.ImportAuthorization { ImportAuthorizationId = Guid.CreateVersion7(), OrganizationId = org, ImportJobId = Guid.CreateVersion7(), RequestedByAuthorityUserId = owner };
        store.ImportAuthorizations.Add(import);
        var proposal = new RetentionPurgeAuthorization
        {
            RetentionPurgeAuthorizationId = Guid.CreateVersion7(), OrganizationId = org, DispositionBasisName = RetentionDispositionBasisNames.RetentionPolicy, AuthorizationScopeDigestHex = new string('b', 64),
            ProposedByAuthorityUserId = owner, AuthorizationProposedOn = clock.GetUtcNow(), AuthorizationExpiresOn = clock.GetUtcNow().AddDays(1), AuthorizationModifiedOn = clock.GetUtcNow(),
        };
        store.RetentionAuthorizations.Add(proposal);

        var caseId = await AdvanceToAsync(OffboardingStates.Revoked);
        var c = Case(caseId);
        Assert.Equal((DataGovernanceGrantStatuses.Withdrawn, DataGovernanceGrantStatuses.Revoked), (requested.GrantStatusName, approved.GrantStatusName));
        Assert.Equal(OffboardingRevocation.ReasonCode, approved.GrantRevocationReasonCode);
        Assert.NotNull(import.AuthorizationRevokedOn);
        Assert.Equal(RetentionPurgeAuthorizationStates.Withdrawn, proposal.AuthorizationStatusName);
        Assert.Equal((2, 1, 1), (c.RevokedGovernanceGrantCount, c.RevokedImportAuthorizationCount, c.WithdrawnPurgeProposalCount));
        Assert.Equal(new[] { owner, secondOwner }.Order(), OffboardingRevocation.Recipients(c).Order()); // owners just before revocation (m4)

        // No export can be authorized for a revoked organization (any intent, any scope).
        await using (var scope = await store.BeginScopeAsync(Ct))
        {
            foreach (var (intent, kind) in new[] { (ExportIntents.FullTenantAuthorized, ExportScopeKinds.Organization), (ExportIntents.MigrationPackage, ExportScopeKinds.Organization), (ExportIntents.AuthorizedProjection, ExportScopeKinds.Form) })
            {
                Assert.Equal(AuthorityErrorCodes.OrganizationOffboarded, await RefusedAsync(() => OffboardingRevocation.RequireExportAllowedAsync(scope, State(org), intent, kind, Ct)));
            }

            // The bound export stays retrievable by an owner named on the case; nothing else does.
            Assert.True(await OffboardingRevocation.IsBoundOffboardingExportAsync(scope, State(org), c.ExportAuthorizationId!.Value, owner, Ct));
            Assert.False(await OffboardingRevocation.IsBoundOffboardingExportAsync(scope, State(org), c.ExportAuthorizationId.Value, member, Ct));
            Assert.False(await OffboardingRevocation.IsBoundOffboardingExportAsync(scope, State(org), Guid.CreateVersion7(), owner, Ct));
        }

        // New sessions: refused for a former member, admitted for an owner named on the case (receipt reader); another organization is unaffected.
        var sessions = new Application.Features.Sessions.SessionService(store, clock, new Application.Features.Sessions.SessionOptions());
        CreateSessionRequest Session(Guid organizationId) => new(organizationId, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), clock.GetUtcNow().AddHours(1));
        Assert.Equal(AuthorityErrorCodes.OrganizationOffboarded, await RefusedAsync(() => sessions.CreateAsync(UserActor(member), Session(org), Guid.CreateVersion7(), Ct)));
        Assert.True((await sessions.CreateAsync(UserActor(secondOwner), Session(org), Guid.CreateVersion7(), Ct)).Valid);
        Assert.True((await sessions.CreateAsync(UserActor(otherOwner), Session(otherOrg), Guid.CreateVersion7(), Ct)).Valid);
    }

    [Fact]
    public async Task C17B1WhileFrozenOnlyTheCasesOrganizationFullExportCanBeAuthorized()
    {
        var caseId = await AdvanceToAsync(OffboardingStates.Frozen);
        await using var scope = await store.BeginScopeAsync(Ct);
        await OffboardingRevocation.RequireExportAllowedAsync(scope, State(org), ExportIntents.FullTenantAuthorized, ExportScopeKinds.Organization, Ct);
        foreach (var (intent, kind) in new[] { (ExportIntents.FullTenantAuthorized, ExportScopeKinds.Form), (ExportIntents.MigrationPackage, ExportScopeKinds.Organization), (ExportIntents.AuthorizedProjection, ExportScopeKinds.Form) })
        {
            Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await RefusedAsync(() => OffboardingRevocation.RequireExportAllowedAsync(scope, State(org), intent, kind, Ct)));
        }

        // Once the export is confirmed the case no longer awaits Export: no further export.
        PublishExport(clock.GetUtcNow().AddMinutes(1));
        await StageAsync(caseId, OffboardingStages.Export);
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, await RefusedAsync(() => OffboardingRevocation.RequireExportAllowedAsync(scope, State(org), ExportIntents.FullTenantAuthorized, ExportScopeKinds.Organization, Ct)));
        await OffboardingRevocation.RequireExportAllowedAsync(scope, State(otherOrg), ExportIntents.AuthorizedProjection, ExportScopeKinds.Form, Ct); // another organization
    }

    [Fact]
    public async Task C17M1AnAuthorityDbRestoredToBeforeRevokeRegainsEveryRevocationOnReplay()
    {
        var approved = Grant(DataGovernanceGrantStatuses.Approved);
        store.DataGovernanceGrants.Add(approved);
        var caseId = await AdvanceToAsync(OffboardingStates.HoldsEvaluated);
        var before = RevocationSnapshot();
        await StageAsync(caseId, OffboardingStages.Revoke);
        Assert.Equal(DataGovernanceGrantStatuses.Revoked, approved.GrantStatusName);

        // AuthorityDb restored to before Revoke: the case, sessions, unlocks, export authorizations and grants are as they were.
        Restore(before.Platform);
        RestoreRevocation(before);
        Assert.Contains(store.Sessions, x => x.OrganizationId == org && x.SessionRevokedOn is null);
        Assert.Equal(DataGovernanceGrantStatuses.Approved, store.DataGovernanceGrants.Single().GrantStatusName);

        var flushes = store.FlushCount;
        var replay = await Journal.ReplayAsync("test-operator", Guid.CreateVersion7(), Ct);
        Assert.True(replay.GateOpen);
        Assert.Equal(replay.EventsReplayed, store.FlushCount - flushes); // C17 re-review R-1: one write per replayed event (the guards see single steps)
        Assert.Equal(OffboardingStates.Revoked, Case(caseId).OffboardingStateName);
        Assert.All(store.Sessions.Where(x => x.OrganizationId == org), x => Assert.NotNull(x.SessionRevokedOn));
        Assert.All(store.RecordUnlocks.Where(u => u.OrganizationId == org), u => Assert.NotNull(u.UnlockRevokedOn));
        Assert.All(store.ExportAuthorizations.Where(e => e.OrganizationId == org && e.ExportAuthorizationId != Case(caseId).ExportAuthorizationId), e => Assert.NotNull(e.AuthorizationRevokedOn));
        Assert.Equal(DataGovernanceGrantStatuses.Revoked, store.DataGovernanceGrants.Single().GrantStatusName);
        Assert.Null(store.Sessions.Single(x => x.OrganizationId == otherOrg).SessionRevokedOn);
    }

    private sealed record RevocationState(StoreSnapshot Platform, string Sessions, string Unlocks, string Exports, string Grants);

    private RevocationState RevocationSnapshot() => new(Snapshot(), JsonSerializer.Serialize(store.Sessions), JsonSerializer.Serialize(store.RecordUnlocks), JsonSerializer.Serialize(store.ExportAuthorizations),
        JsonSerializer.Serialize(store.DataGovernanceGrants));

    private void RestoreRevocation(RevocationState s)
    {
        static void Reset<T>(List<T> list, string json)
        {
            list.Clear();
            list.AddRange(JsonSerializer.Deserialize<List<T>>(json)!);
        }

        Reset(store.Sessions, s.Sessions);
        Reset(store.RecordUnlocks, s.Unlocks);
        Reset(store.ExportAuthorizations, s.Exports);
        Reset(store.DataGovernanceGrants, s.Grants);
    }

    // ---- fakes ----

    private sealed record StoreSnapshot(string Cases, string Approvals, string Evidence, string Journal, string Head, string Organization);

    private StoreSnapshot Snapshot() => new(JsonSerializer.Serialize(store.OffboardingCases), JsonSerializer.Serialize(store.OffboardingApprovals), JsonSerializer.Serialize(store.PlatformEvidenceUses),
        JsonSerializer.Serialize(store.PlatformJournal), JsonSerializer.Serialize(store.PlatformHead), JsonSerializer.Serialize(State(org)));

    private void Restore(StoreSnapshot s)
    {
        static void Reset<T>(List<T> list, string json)
        {
            list.Clear();
            list.AddRange(JsonSerializer.Deserialize<List<T>>(json)!);
        }

        Reset(store.OffboardingCases, s.Cases);
        Reset(store.OffboardingApprovals, s.Approvals);
        Reset(store.PlatformEvidenceUses, s.Evidence);
        Reset(store.PlatformJournal, s.Journal);
        store.PlatformHead = JsonSerializer.Deserialize<PlatformJournalHead>(s.Head);
        var organization = JsonSerializer.Deserialize<OrganizationAuthorizationState>(s.Organization)!;
        var current = State(org);
        current.OrganizationWriteFenceEnabled = organization.OrganizationWriteFenceEnabled;
        current.OrganizationWriteFencedOn = organization.OrganizationWriteFencedOn;
        current.OrganizationOffboardingCaseId = organization.OrganizationOffboardingCaseId;
    }

    private sealed class SwitchableArchive : ISecurityEventArchive
    {
        private readonly InMemorySecurityEventArchive inner = new();

        public bool Available { get; set; } = true;

        public string ArchiveName => "Switchable(InMemory)";

        public Task<ArchiveReceipt> AppendAsync(Guid organizationId, string streamName, long streamRevision, ReadOnlyMemory<byte> eventBody, byte[] expectedDigest, CancellationToken cancellationToken) =>
            Available ? inner.AppendAsync(organizationId, streamName, streamRevision, eventBody, expectedDigest, cancellationToken) : throw new ArchiveUnavailableException("archive down (test)");

        public Task<(bool Ready, string Detail)> ProbeAsync(CancellationToken cancellationToken) => Task.FromResult((Available, "test"));

        public Task<byte[]?> ReadAsync(Guid organizationId, string streamName, long streamRevision, CancellationToken cancellationToken) =>
            Available ? inner.ReadAsync(organizationId, streamName, streamRevision, cancellationToken) : throw new ArchiveUnavailableException("archive down (test)");
    }

    private sealed class RecordingAlerts : ISecurityAlertSink
    {
        public List<SecurityAlert> Raised { get; } = [];

        public void Raise(SecurityAlert alert) => Raised.Add(alert);
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan by) => now += by;
    }
}
