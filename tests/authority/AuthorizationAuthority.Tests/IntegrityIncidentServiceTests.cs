using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Audit;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SecurityOverview;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Keys;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C16 (SD-1, SD-2, SD-3, PG-057): the integrity-incident journal query and the journaled incident dispositions over the
/// in-memory store, with the organization permission check stubbed per role (the SpiceDB decision itself is covered by the
/// schema assertions below and by <see cref="PermissionCheckService.MapCheck"/>). PostgreSQL SQL paths run in Stage B (not run here).
/// </summary>
public sealed class IntegrityIncidentServiceTests
{
    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid OtherOrg = Guid.CreateVersion7();
    private static readonly Guid Admin = Guid.CreateVersion7();
    private static readonly Guid Auditor = Guid.CreateVersion7();
    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly Guid Member = Guid.CreateVersion7();
    private const string Issuer = "https://idp.test.invalid";

    private readonly InMemoryAuthorityStore store = new();
    private readonly OrganizationAuthorizationState state;
    private long contentRevision = 10;

    public IntegrityIncidentServiceTests()
    {
        state = new OrganizationAuthorizationState { OrganizationId = Org, OrganizationDisplayName = "Org", AuthorizationRevision = 4, ProjectionAppliedRevision = 4, ProjectionZedToken = "t", ContentIntegrityRevision = 10 };
        store.Organizations.Add(state);
        store.Organizations.Add(new OrganizationAuthorizationState { OrganizationId = OtherOrg, OrganizationDisplayName = "Other", AuthorizationRevision = 1, ProjectionAppliedRevision = 1, ProjectionZedToken = "t" });
        foreach (var user in new[] { Admin, Auditor, Owner, Member })
        {
            store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = Org, AuthorityUserId = user, IdentityIssuerUri = Issuer, IdentitySubjectIdentifier = Subject(user), IdentityBindingEnabled = true });
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Subject(Guid user) => "subject-" + user.ToString("N");

    private static VerifiedActor Actor(Guid user) => new(Issuer, Subject(user), "enterpriseforms-api");

    /// <summary>The SpiceDB permissions of the schema, per role (organization_owner, system_administrator, security_auditor).</summary>
    private static bool Holds(Guid user, RequestedAction action) => action switch
    {
        RequestedAction.AdministerSecurity => user == Admin,
        RequestedAction.ViewSecurityIncidents => user == Admin || user == Auditor,
        RequestedAction.ViewSecuritySummary => user == Admin || user == Owner,
        _ => false,
    };

    private IntegrityIncidentService Service() => new(store, new RolePermissions(), TimeProvider.System);

    private sealed class RolePermissions : IOrganizationPermissionCheck
    {
        public Task<PermissionDecision> CheckAsync(VerifiedActor actor, PermissionCheckRequest request, Guid correlationId, CancellationToken cancellationToken)
        {
            var user = new[] { Admin, Auditor, Owner, Member }.Single(u => Subject(u) == actor.SubjectIdentifier);
            return Task.FromResult(new PermissionDecision(Holds(user, request.RequestedAction), null, 4, 4, null, correlationId));
        }
    }

    private Guid JournalFailure(Guid organization, Guid record, string code = "ROW_SIGNATURE_MISMATCH", string? workload = null)
    {
        var target = store.Organizations.Single(o => o.OrganizationId == organization);
        var revision = ++contentRevision; // the content-stream revision of this entry (the state's own revision is not advanced here)
        var correlation = Guid.CreateVersion7();
        object body = workload is null
            ? new { FormRecordId = record, CommittedContentRevision = 3L, CommittedOperationId = (Guid?)null, FailureReasonCode = code, ObservedByUserId = Member, CorrelationId = correlation }
            : new { FormRecordId = record, CommittedContentRevision = 3L, CommittedOperationId = (Guid?)null, FailureReasonCode = code, ObservedByWorkloadName = workload, ScopingSecurityCommandId = Guid.CreateVersion7(), CorrelationId = correlation };
        store.Journal.Add(JournalChain.Append(target, JournalStreamNames.Content, revision, IntegrityIncidentService.IntegrityFailureEventKind, body, null, null, TimeProvider.System));
        return correlation;
    }

    private static IntegrityIncidentQueryRequest Query(int pageSize = 10, long? before = null, Guid? organization = null) => new(organization ?? Org, pageSize, before, Guid.CreateVersion7());

    [Fact]
    public async Task SecurityAdministratorsAndAuditorsReadJournaledFailuresAndOthersAreRefused()
    {
        var record = Guid.CreateVersion7();
        var correlation = JournalFailure(Org, record);
        JournalFailure(Org, Guid.CreateVersion7(), "MANIFEST_LEAF_MISSING", workload: "protection-verifier");
        JournalFailure(OtherOrg, Guid.CreateVersion7()); // another organization's evidence is never returned

        foreach (var reader in new[] { Admin, Auditor })
        {
            var page = await Service().QueryAsync(Actor(reader), Query(), Ct);
            Assert.Equal(2, page.TotalIncidentCount);
            Assert.Equal(2, page.Items.Count);
            Assert.Equal(Org, page.OrganizationId);
            var census = page.Items[0]; // newest first
            Assert.Equal(IntegrityIncidentObserverKinds.Workload, census.ObserverKind);
            Assert.Equal("protection-verifier", census.ObservedByWorkloadName);
            Assert.Null(census.ObservedByUserId);
            var user = page.Items[1];
            Assert.Equal(record, user.FormRecordId);
            Assert.Equal(IntegrityIncidentObserverKinds.User, user.ObserverKind);
            Assert.Equal(correlation, user.CorrelationId);
            Assert.Equal(ArchiveDeliveryStates.Pending, user.ArchiveDeliveryState);
            Assert.Matches("^[0-9a-f]{64}$", user.JournalEntryDigestHex);
        }

        foreach (var refused in new[] { Owner, Member })
        {
            var ex = await Assert.ThrowsAsync<AuthorityException>(() => Service().QueryAsync(Actor(refused), Query(), Ct));
            Assert.Equal(403, ex.HttpStatusCode);
        }
    }

    [Fact]
    public async Task JournaledFailuresArePagedByStreamRevision()
    {
        for (var i = 0; i < 5; i++)
        {
            JournalFailure(Org, Guid.CreateVersion7());
        }

        var first = await Service().QueryAsync(Actor(Admin), Query(pageSize: 2), Ct);
        Assert.Equal(2, first.Items.Count);
        Assert.NotNull(first.NextBeforeStreamRevision);
        var second = await Service().QueryAsync(Actor(Admin), Query(pageSize: 2, before: first.NextBeforeStreamRevision), Ct);
        var third = await Service().QueryAsync(Actor(Admin), Query(pageSize: 2, before: second.NextBeforeStreamRevision), Ct);
        Assert.Single(third.Items);
        Assert.Null(third.NextBeforeStreamRevision);
        Assert.Equal(5, first.Items.Concat(second.Items).Concat(third.Items).Select(i => i.JournalStreamRevision).Distinct().Count());
        await Assert.ThrowsAsync<AuthorityException>(() => Service().QueryAsync(Actor(Admin), Query(pageSize: 51), Ct));
    }

    private static RecordIncidentDispositionRequest Disposition(Guid incident, string status = "Investigating", string? digest = null, long revision = 2, Guid? assignee = null) =>
        new(Org, incident, status, assignee, digest, revision, Guid.CreateVersion7());

    [Fact]
    public async Task OnlySecurityAdministratorsRecordDispositionsAndEachIsAHashChainedAuditEntryWithoutFreeText()
    {
        var incident = Guid.CreateVersion7();
        foreach (var refused in new[] { Auditor, Owner, Member })
        {
            Assert.Equal(403, (await Assert.ThrowsAsync<AuthorityException>(() => Service().RecordDispositionAsync(Actor(refused), Disposition(incident), Ct))).HttpStatusCode);
        }

        Assert.DoesNotContain(store.Journal, e => e.JournalEventKind == IntegrityIncidentService.DispositionEventKind);
        var revisionBefore = state.AuthorizationRevision;
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("found and fixed"u8));
        var first = await Service().RecordDispositionAsync(Actor(Admin), Disposition(incident, assignee: Admin), Ct);
        var second = await Service().RecordDispositionAsync(Actor(Admin), Disposition(incident, "Resolved", digest, 3, Admin), Ct);

        var entries = store.Journal.Where(e => e.JournalEventKind == IntegrityIncidentService.DispositionEventKind).OrderBy(e => e.JournalStreamRevision).ToList();
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Equal(JournalStreamNames.Audit, e.JournalStreamName));
        Assert.Equal(first.JournalStreamRevision + 1, second.JournalStreamRevision);
        // Tamper evidence: the second entry chains to the first entry's digest, and the digest is the one reported to the caller.
        Assert.Equal(entries[0].JournalEventDigest, entries[1].JournalPreviousDigest);
        Assert.Equal(second.JournalEntryDigestHex, Convert.ToHexStringLower(entries[1].JournalEventDigest));
        Assert.Equal(revisionBefore, state.AuthorizationRevision); // no authorization change
        Assert.DoesNotContain("found and fixed", entries[1].JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Contains(digest, entries[1].JournalEventBodyJson, StringComparison.Ordinal);

        // Read back by Security Administrators and Security Auditors, newest first; another incident's entries are not included.
        await Service().RecordDispositionAsync(Actor(Admin), Disposition(Guid.CreateVersion7()), Ct);
        foreach (var reader in new[] { Admin, Auditor })
        {
            var history = await Service().DispositionsAsync(Actor(reader), new IncidentDispositionQueryRequest(Org, incident, Guid.CreateVersion7()), Ct);
            Assert.Equal(["Resolved", "Investigating"], history.Items.Select(d => d.IncidentStatusName));
            Assert.True(history.Items[0].ResolutionExplanationDigestPresent);
            Assert.Equal(digest, history.Items[0].ResolutionExplanationDigestHex);
            Assert.Equal(Admin, history.Items[0].ActorUserId);
            Assert.Equal(Admin, history.Items[0].AssignedToUserId);
            Assert.Equal(3, history.Items[0].IncidentRevision);
        }

        Assert.Equal(403, (await Assert.ThrowsAsync<AuthorityException>(() => Service().DispositionsAsync(Actor(Owner), new IncidentDispositionQueryRequest(Org, incident, Guid.CreateVersion7()), Ct))).HttpStatusCode);
    }

    [Fact]
    public async Task ANoteIsJournaledAsItsIdAndTextDigestOnlyAndBothAreRequiredTogether()
    {
        // C16-AIR-13: the note text never reaches the Authority; its id and SHA-256 are journaled and read back.
        var incident = Guid.CreateVersion7();
        var note = Guid.CreateVersion7();
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("checked receipts"u8));
        await Service().RecordDispositionAsync(Actor(Admin), Disposition(incident) with { SecurityIncidentNoteId = note, InvestigationNoteDigestHex = digest }, Ct);
        var entry = store.Journal.Single(e => e.JournalEventKind == IntegrityIncidentService.DispositionEventKind);
        Assert.DoesNotContain("checked receipts", entry.JournalEventBodyJson, StringComparison.Ordinal);
        var read = Assert.Single((await Service().DispositionsAsync(Actor(Auditor), new IncidentDispositionQueryRequest(Org, incident, Guid.CreateVersion7()), Ct)).Items);
        Assert.Equal(note, read.SecurityIncidentNoteId);
        Assert.Equal(digest, read.InvestigationNoteDigestHex);

        Assert.Throws<AuthorityException>(() => IntegrityIncidentService.ValidateDisposition(Disposition(incident) with { SecurityIncidentNoteId = note }));
        Assert.Throws<AuthorityException>(() => IntegrityIncidentService.ValidateDisposition(Disposition(incident) with { InvestigationNoteDigestHex = digest }));
        Assert.Throws<AuthorityException>(() => IntegrityIncidentService.ValidateDisposition(Disposition(incident) with { SecurityIncidentNoteId = note, InvestigationNoteDigestHex = "not-a-digest" }));
    }

    [Fact]
    public async Task ADispositionBodyThatNamesAnotherIncidentIsNotReturned()
    {
        // The SQL pre-filter compares a body field; the service re-checks the parsed body (a forged or altered entry is dropped).
        var incident = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await Service().RecordDispositionAsync(Actor(Admin), Disposition(other), Ct);
        var entry = store.Journal.Single(e => e.JournalEventKind == IntegrityIncidentService.DispositionEventKind);
        Assert.Null(IntegrityIncidentService.Disposition(entry, incident));
        Assert.NotNull(IntegrityIncidentService.Disposition(entry, other));
    }

    [Theory]
    [InlineData("Investigating", true)] // a resolution digest only on a closing status
    [InlineData("Resolved", false)] // malformed digest
    [InlineData("Closed", false)] // unknown status
    public void InvalidDispositionsAreRefused(string status, bool wellFormedDigest)
    {
        var digest = wellFormedDigest ? new string('a', 64) : "NOT-A-DIGEST";
        var ex = Assert.Throws<AuthorityException>(() => IntegrityIncidentService.ValidateDisposition(Disposition(Guid.CreateVersion7(), status, digest)));
        Assert.Equal(422, ex.HttpStatusCode);
    }

    [Fact]
    public void AClosingDispositionWithoutADigestAndAnOpenOneAreAccepted()
    {
        IntegrityIncidentService.ValidateDisposition(Disposition(Guid.CreateVersion7(), "FalsePositive"));
        IntegrityIncidentService.ValidateDisposition(Disposition(Guid.CreateVersion7(), "Resolved", new string('0', 64)));
        IntegrityIncidentService.ValidateDisposition(Disposition(Guid.CreateVersion7(), "Open"));
    }

    // ---- PG-057 trust section (Effective-edge rule, Security Administrators only; counts only) ----

    [Fact]
    public async Task TheTrustSectionGivesProviderVersionsAndCountsToSecurityAdministratorsOnly()
    {
        Grant(Admin, OrganizationRoleNames.SystemAdministrator);
        Grant(Auditor, OrganizationRoleNames.SecurityAuditor);
        store.Keys.Add(new IntegrityKeyRegistration { IntegrityKeyRegistrationId = Guid.CreateVersion7(), OrganizationId = Org, ProviderName = "VaultTransit", ProviderKeyName = "secret-key-name", CurrentSigningKeyVersion = 3, MinimumVerificationKeyVersion = 2 });
        store.Heads.Add(new RecordContentHead { OrganizationId = Org, FormRecordId = Guid.CreateVersion7(), ContentHeadQuarantined = true });
        store.Heads.Add(new RecordContentHead { OrganizationId = Org, FormRecordId = Guid.CreateVersion7() });
        store.Heads.Add(new RecordContentHead { OrganizationId = OtherOrg, FormRecordId = Guid.CreateVersion7(), ContentHeadQuarantined = true });
        JournalFailure(Org, Guid.CreateVersion7());
        JournalFailure(Org, Guid.CreateVersion7());

        var overview = new SecurityOverviewService(store, TimeProvider.System);
        var response = await overview.ReadAsync(Actor(Admin), SecurityOverviewSections.Trust, new SecurityOverviewRequest(Org, Guid.CreateVersion7()), Ct);
        var trust = Assert.IsType<SecurityOverviewTrust>(response.Trust);
        Assert.Equal("VaultTransit", trust.SigningProviderName);
        Assert.Equal(3, trust.CurrentSigningKeyVersion);
        Assert.Equal(2, trust.MinimumVerificationKeyVersion);
        Assert.Equal(1, trust.QuarantinedRecordCount);
        Assert.Equal(2, trust.IntegrityIncidentCount);
        Assert.NotNull(trust.LatestIntegrityIncidentOn);
        Assert.DoesNotContain("secret-key-name", JsonSerializer.Serialize(response), StringComparison.Ordinal);

        foreach (var refused in new[] { Auditor, Owner, Member })
        {
            Assert.Equal(404, (await Assert.ThrowsAsync<AuthorityException>(() => overview.ReadAsync(Actor(refused), SecurityOverviewSections.Trust, new SecurityOverviewRequest(Org, Guid.CreateVersion7()), Ct))).HttpStatusCode);
        }
    }

    private void Grant(Guid user, string role)
    {
        var command = new SecurityCommand
        {
            SecurityCommandId = Guid.CreateVersion7(), OrganizationId = Org, ActorIdentityBindingId = Guid.CreateVersion7(), CommandKindName = "GrantSystemRole", CommandIdempotencyKey = Guid.NewGuid().ToString("N"),
            CommandStateName = SecurityCommandStates.Effective, CommittedAuthorizationRevision = 2, CommandCreatedOn = DateTimeOffset.UtcNow, CommandModifiedOn = DateTimeOffset.UtcNow, CommandPayloadJson = "{}",
        };
        store.Commands.Add(command);
        store.Edges.Add(new AuthorityRelationshipEdge
        {
            AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = ResourceTypeNames.Organization, ResourceEntityId = Org, RelationshipName = role,
            SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = user, CreatedBySecurityCommandId = command.SecurityCommandId, RelationshipCreatedOn = DateTimeOffset.UtcNow,
        });
    }

    // ---- SD-2 / SD-3 permission mapping and schema ----

    [Theory]
    [InlineData(RequestedAction.ViewSecuritySummary, "view_security_summary")]
    [InlineData(RequestedAction.ViewSecurityIncidents, "view_security_incidents")]
    public void TheNewOrganizationActionsMapToTheirSpiceDbPermissions(RequestedAction action, string permission)
    {
        var (check, registry, _) = PermissionCheckService.MapCheck(new PermissionCheckRequest(Org, new ResourceRef(ResourceKind.Organization, Org), action), Admin);
        Assert.Equal(permission, check.Permission);
        Assert.Equal(ResourceTypeNames.Organization, check.ResourceType);
        Assert.False(registry);
        Assert.Throws<AuthorityException>(() => PermissionCheckService.MapCheck(new PermissionCheckRequest(Org, new ResourceRef(ResourceKind.FormRecord, Guid.CreateVersion7()), action), Admin));
    }

    [Fact]
    public void TheSchemaGrantsTheSummaryToOwnersAndAdministratorsAndIncidentReadingToAdministratorsAndAuditors()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "EnterpriseForms.All.slnx")))
        {
            root = root.Parent;
        }

        var schema = File.ReadAllText(Path.Combine(root!.FullName, "src", "authority", "AuthorizationAuthority.Infrastructure", "SpiceDb", "authority.schema.zed")).Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = schema.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("permission view_security_", StringComparison.Ordinal)).ToList();
        Assert.Equal(["permission view_security_summary = organization_owner + system_administrator", "permission view_security_incidents = system_administrator + security_auditor"], lines);
    }
}
