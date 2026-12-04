using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Organizations.Retention;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using EnterpriseForms.Domain.Features.Organizations.Retention;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C16 test world: the retention handlers, engine and worker over an in-memory retention store (records, attachment versions, access
/// requests, holds, policies, proposals, runs, items, audit counts), a fake Authority retention port that enforces the two-person rule and
/// records purges, an in-memory object store and an Authority permission client answering from role sets.
/// </summary>
internal sealed class C16RetentionWorld
{
    public static readonly Guid Organization = Guid.CreateVersion7();
    public static readonly Guid OtherOrganization = Guid.CreateVersion7();
    public static readonly Guid Owner = Guid.CreateVersion7();
    public static readonly Guid SecurityAdministrator = Guid.CreateVersion7();
    public static readonly Guid Member = Guid.CreateVersion7();
    public static readonly Guid Form = Guid.CreateVersion7();

    public C16RetentionWorld()
    {
        Clock = new C12ExportWorld.MovableClock(DateTimeOffset.UtcNow);
        Store = new MemoryRetentionStore();
        Authority = new FakeRetentionAuthority();
        Storage = new MemoryObjects();
        Options = new RetentionOptions { ItemsPerCall = 200 };
        Engine = new RetentionDispositionService(Store, Authority, Storage, Clock, Options);
        var permissions = C12ExportWorld.Create<IAuthorizationAuthorityClient>((method, args) => method.Name switch
        {
            nameof(IAuthorizationAuthorityClient.CheckPermissionsBatchAsync) => Task.FromResult<IReadOnlyList<PermissionDecision>>(((IReadOnlyList<PermissionCheckRequest>)args[1]!)
                .Select(r => new PermissionDecision(Allowed(((DelegatedUserContext)args[0]!).SubjectIdentifier, r.RequestedAction), null, 1, 1, null, Guid.Empty)).ToList()),
            _ => throw new NotSupportedException(method.Name),
        });
        Handlers = new RetentionHandlers(Store, permissions, Authority, Engine, Clock, Options);
        Worker = new RetentionWorkerService(Store, Engine, Clock, Options);
    }

    public C12ExportWorld.MovableClock Clock { get; }

    public MemoryRetentionStore Store { get; }

    public FakeRetentionAuthority Authority { get; }

    public MemoryObjects Storage { get; }

    public RetentionOptions Options { get; }

    public RetentionDispositionService Engine { get; }

    public RetentionHandlers Handlers { get; }

    public RetentionWorkerService Worker { get; }

    private static bool Allowed(string subject, ProtectedAction action) =>
        (action == ProtectedAction.ManageOrganization && subject == Owner.ToString("D")) || (action == ProtectedAction.AdministerSecurity && subject == SecurityAdministrator.ToString("D"));

    public static RequestContext Context(Guid user, Guid? organization = null) => new(organization ?? Organization, user, "https://issuer.test", user.ToString("D"), "User " + user.ToString("N")[..4], "assertion", Guid.CreateVersion7());

    /// <summary>An archived record modified <paramref name="ageDays"/> days ago, with one attachment version (two versions when <paramref name="superseded"/>).</summary>
    public MemoryRetentionStore.RecordRow AddArchivedRecord(int ageDays, Guid? organization = null, Guid? form = null)
    {
        var record = new MemoryRetentionStore.RecordRow(Guid.CreateVersion7(), organization ?? Organization, form ?? Form, "Archived", Clock.GetUtcNow().AddDays(-ageDays));
        Store.Records.Add(record);
        var key = "documents/" + Guid.CreateVersion7().ToString("N");
        Store.Versions.Add(new MemoryRetentionStore.VersionRow(Guid.CreateVersion7(), record.FormRecordId, record.TenantId, key, Current: true, record.ModifiedOn));
        Storage.Objects.Add(key);
        return record;
    }

    public async Task SetPolicyAsync(string category, int days, bool enabled = true) =>
        await Handlers.UpdatePolicyAsync(Context(Owner), category, new Contracts.Features.UpdateRetentionPolicyRequest(days, enabled, null), CancellationToken.None);

    public async Task<Guid> ProposeAndApproveAsync(params string[] categories)
    {
        var proposal = await Handlers.ProposeAsync(Context(Owner), new Contracts.Features.ProposeRetentionPurgeRequest("Organization", null, categories, "Retention review of archived records"), CancellationToken.None);
        await Handlers.DecideAsync(Context(SecurityAdministrator), proposal.RetentionPurgeProposalId, new Contracts.Features.DecideRetentionPurgeRequest(true, null, true), CancellationToken.None);
        return proposal.RetentionPurgeProposalId;
    }

    internal sealed class MemoryObjects : IFileStorageProvider
    {
        public HashSet<string> Objects { get; } = [];

        public string ProviderName => "Memory";

        public Task DeleteAsync(StorageArea area, string objectKey, CancellationToken cancellationToken)
        {
            Objects.Remove(objectKey);
            return Task.CompletedTask;
        }

        public Task StageChunkAsync(string objectKey, int chunkIndex, Stream content, long length, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task CommitStagedChunksAsync(string objectKey, int chunkCount, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(StorageArea area, string objectKey, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task UploadAsync(StorageArea area, string objectKey, Stream content, string contentType, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<(bool Ready, string Detail)> ProbeAsync(CancellationToken cancellationToken) => Task.FromResult((true, "memory"));
    }

    /// <summary>The Authority retention port: proposer and decider must differ; purges and field dispositions are recorded (idempotent).</summary>
    internal sealed class FakeRetentionAuthority : IRetentionAuthority
    {
        public Dictionary<Guid, AuthorityRetentionPurgeAuthorization> Authorizations { get; } = [];

        public List<Guid> PurgeCalls { get; } = [];

        public HashSet<Guid> PurgedRecords { get; } = [];

        public HashSet<Guid> QuarantinedRecords { get; } = [];

        public Task<AuthorityRetentionPurgeAuthorization> ProposeRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, string dispositionBasis, string scopeDigestHex, CancellationToken cancellationToken)
        {
            var state = new AuthorityRetentionPurgeAuthorization(retentionPurgeAuthorizationId, organizationId, dispositionBasis, "Proposed", scopeDigestHex, Guid.Parse(user.SubjectIdentifier), DateTimeOffset.UtcNow, null, null, DateTimeOffset.UtcNow.AddDays(30));
            Authorizations[retentionPurgeAuthorizationId] = state;
            return Task.FromResult(state);
        }

        public Task<AuthorityRetentionPurgeAuthorization> DecideRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, bool approve, string? stepUpEvidence, CancellationToken cancellationToken)
        {
            var current = Authorizations[retentionPurgeAuthorizationId];
            var decider = Guid.Parse(user.SubjectIdentifier);
            if (decider == current.ProposedByAuthorityUserId)
            {
                throw new AuthorityClientException(AuthorityRetentionErrorCodes.SelfApprovalRefused, 403, false);
            }

            if (approve && stepUpEvidence is null)
            {
                throw new AuthorityClientException("STEP_UP_REQUIRED", 403, false);
            }

            var decided = current with { AuthorizationStatus = approve ? "Approved" : "Rejected", DecidedByAuthorityUserId = decider, AuthorizationDecidedOn = DateTimeOffset.UtcNow };
            Authorizations[retentionPurgeAuthorizationId] = decided;
            return Task.FromResult(decided);
        }

        public Task<AuthorityRetentionPurgeAuthorization> WithdrawRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken) =>
            Task.FromResult(Authorizations[retentionPurgeAuthorizationId] = Authorizations[retentionPurgeAuthorizationId] with { AuthorizationStatus = "Withdrawn" });

        public Task<AuthorityRetentionPurgeAuthorization> GetRetentionPurgeAsWorkloadAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken) =>
            Authorizations.TryGetValue(retentionPurgeAuthorizationId, out var state) && state.OrganizationId == organizationId
                ? Task.FromResult(state)
                : throw new AuthorityClientException("NOT_FOUND", 404, false);

        public Task<AuthorityPurgeRecordResult> PurgeRecordContentAsWorkloadAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, CancellationToken cancellationToken)
        {
            PurgeCalls.Add(formRecordId);
            if (Authorizations[retentionPurgeAuthorizationId].AuthorizationStatus != "Approved")
            {
                throw new AuthorityClientException(AuthorityRetentionErrorCodes.AuthorizationConflict, 409, false);
            }

            if (QuarantinedRecords.Contains(formRecordId))
            {
                throw new AuthorityClientException(AuthorityRetentionErrorCodes.RecordQuarantined, 409, false);
            }

            var already = !PurgedRecords.Add(formRecordId);
            return Task.FromResult(new AuthorityPurgeRecordResult(formRecordId, already, 3, DateTimeOffset.UtcNow));
        }

        public Task<AuthorityDisposeFieldHistoryResult> DisposeFieldHistoryAsWorkloadAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, Guid fieldDefinitionId, CancellationToken cancellationToken) =>
            Task.FromResult(new AuthorityDisposeFieldHistoryResult(formRecordId, fieldDefinitionId, 3, Guid.CreateVersion7(), false));
    }
}
