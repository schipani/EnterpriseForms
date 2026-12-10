using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.FormRecords.Ports;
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
        var reader = C12ExportWorld.Create<IAcceptedRecordItemsReader>((method, args) => method.Name switch
        {
            nameof(IAcceptedRecordItemsReader.ReadObservedItemsAsync) => Task.FromResult<IReadOnlyList<StagedContentItem>>([]),
            _ => throw new NotSupportedException(method.Name),
        });
        Engine = new RetentionDispositionService(Store, Authority, reader, Storage, Clock, Options);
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
    /// <remarks>The same facts are registered with the fake Authority (its own registry), so a test can make the two disagree.</remarks>
    public MemoryRetentionStore.RecordRow AddArchivedRecord(int ageDays, Guid? organization = null, Guid? form = null)
    {
        var record = new MemoryRetentionStore.RecordRow(Guid.CreateVersion7(), organization ?? Organization, form ?? Form, "Archived", Clock.GetUtcNow().AddDays(-ageDays));
        Store.Records.Add(record);
        Authority.Records[record.FormRecordId] = new FakeRetentionAuthority.AuthorityRecord(record.TenantId, record.FormDefinitionId, "Archived", record.ModifiedOn);
        var attachment = Guid.CreateVersion7();
        var key = $"documents/{record.TenantId:N}/{record.FormRecordId:N}/{attachment:N}/v1-{Guid.CreateVersion7():N}";
        var version = new MemoryRetentionStore.VersionRow(Guid.CreateVersion7(), record.FormRecordId, record.TenantId, key, Current: true, record.ModifiedOn) { FileAttachmentId = attachment, VersionNumber = 1 };
        Store.Versions.Add(version);
        Authority.CurrentVersions.Add((version.FileAttachmentId, 1));
        Authority.AcceptedVersionRows[(version.FileAttachmentId, 1)] = MemoryRetentionStore.FakeRow(version); // the row the Authority accepted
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

    /// <summary>
    /// The Authority retention ports (user and worker planes). It keeps its own facts, independent of the business store: the record registry
    /// (organization, form, verified header status, head commit time), its legal holds, the current attachment versions and the approved
    /// scope, and decides every disposition from them only (C16-AIR-01/02). Proposer and decider must differ; step-up is required.
    /// </summary>
    internal sealed class FakeRetentionAuthority : IRetentionAuthority, IRetentionWorkerAuthority
    {
        public sealed record AuthorityRecord(Guid OrganizationId, Guid FormDefinitionId, string HeaderStatus, DateTimeOffset HeadCommittedOn);

        public Dictionary<Guid, AuthorityRetentionPurgeAuthorization> Authorizations { get; } = [];

        public Dictionary<Guid, AuthorityRecord> Records { get; } = [];

        public List<AuthorityRetentionLegalHold> Holds { get; } = [];

        public HashSet<(Guid FileAttachmentId, int VersionNumber)> CurrentVersions { get; } = [];

        public HashSet<(Guid FileAttachmentId, int VersionNumber)> DisposedVersions { get; } = [];

        /// <summary>C16-AIR-R01: the attachment-version rows the Authority accepted (stand-in for the leaf digest of the signed row).</summary>
        public Dictionary<(Guid FileAttachmentId, int VersionNumber), string> AcceptedVersionRows { get; } = [];

        public bool HeldScopeDiffers { get; set; }

        private (List<string> Keys, int Unverified) VerifiedKeys(Guid formRecordId, IEnumerable<string> rows, (Guid, int)? only = null)
        {
            var keys = new List<string>();
            var unverified = 0;
            foreach (var row in rows)
            {
                var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(row)).Split('|', 4);
                var identity = (Guid.Parse(parts[1]), int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture));
                if (Guid.Parse(parts[0]) == formRecordId && (only is null || only == identity) && AcceptedVersionRows.TryGetValue(identity, out var accepted) && accepted == row)
                {
                    keys.Add(parts[3]);
                }
                else
                {
                    unverified++;
                }
            }

            return (keys, unverified);
        }

        public List<Guid> PurgeCalls { get; } = [];

        public HashSet<Guid> PurgedRecords { get; } = [];

        public HashSet<Guid> QuarantinedRecords { get; } = [];

        public Task<AuthorityRetentionPurgeAuthorization> ProposeRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, string dispositionBasis, string scopeDigestHex,
            AuthorityRetentionScope scope, CancellationToken cancellationToken)
        {
            var state = new AuthorityRetentionPurgeAuthorization(retentionPurgeAuthorizationId, organizationId, dispositionBasis, "Proposed", scopeDigestHex, Guid.Parse(user.SubjectIdentifier), DateTimeOffset.UtcNow, null, null,
                DateTimeOffset.UtcNow.AddDays(30), scope.ScopeKind, scope.FormDefinitionId, scope.CategoryNames, scope.Cutoffs);
            Authorizations[retentionPurgeAuthorizationId] = state;
            return Task.FromResult(state);
        }

        public Task<AuthorityRetentionPurgeAuthorization> DecideRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, bool approve, string? stepUpEvidence,
            AuthorityRetentionScope? expectedScope, CancellationToken cancellationToken)
        {
            var current = Authorizations[retentionPurgeAuthorizationId];
            if (approve && (expectedScope is null || expectedScope.ScopeKind != current.ScopeKind || expectedScope.FormDefinitionId != current.FormDefinitionId
                            || !expectedScope.CategoryNames.Order().SequenceEqual(current.CategoryNames.Order())))
            {
                throw new AuthorityClientException(AuthorityRetentionErrorCodes.ScopeMismatch, 409, false);
            }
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

        public Task<AuthorityRetentionPurgeAuthorization> GetRetentionPurgeApprovedScopeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken)
        {
            var state = Authorizations[retentionPurgeAuthorizationId];
            return Task.FromResult(HeldScopeDiffers ? state with { ScopeKind = "Organization", FormDefinitionId = null, CategoryNames = [.. state.CategoryNames, "ResolvedAccessRequests"] } : state);
        }

        public Task<IReadOnlyList<AuthorityRetentionLegalHold>> GetRetentionLegalHoldsAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AuthorityRetentionLegalHold>>(Holds.Where(h => h.OrganizationId == organizationId).ToList());

        public Task<AuthorityRetentionPurgeAuthorization> WithdrawRetentionPurgeAsync(DelegatedUserContext user, Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken) =>
            Task.FromResult(Authorizations[retentionPurgeAuthorizationId] = Authorizations[retentionPurgeAuthorizationId] with { AuthorizationStatus = "Withdrawn" });

        public Task<AuthorityRetentionLegalHold> PlaceRetentionLegalHoldAsync(DelegatedUserContext user, Guid organizationId, Guid retentionLegalHoldId, string holdScopeName, Guid? formDefinitionId, Guid? formRecordId,
            string? stepUpEvidence, CancellationToken cancellationToken)
        {
            if (stepUpEvidence is null)
            {
                throw new AuthorityClientException("STEP_UP_REQUIRED", 403, false);
            }

            var hold = new AuthorityRetentionLegalHold(retentionLegalHoldId, organizationId, holdScopeName, formDefinitionId, formRecordId, "Active", Guid.Parse(user.SubjectIdentifier), DateTimeOffset.UtcNow, null, null);
            Holds.Add(hold);
            return Task.FromResult(hold);
        }

        public Task<AuthorityRetentionLegalHold> ReleaseRetentionLegalHoldAsync(DelegatedUserContext user, Guid organizationId, Guid retentionLegalHoldId, string? stepUpEvidence, CancellationToken cancellationToken)
        {
            if (stepUpEvidence is null)
            {
                throw new AuthorityClientException("STEP_UP_REQUIRED", 403, false);
            }

            var index = Holds.FindIndex(h => h.RetentionLegalHoldId == retentionLegalHoldId && h.OrganizationId == organizationId);
            Holds[index] = Holds[index] with { HoldStatusName = "Released", ReleasedByAuthorityUserId = Guid.Parse(user.SubjectIdentifier), HoldReleasedOn = DateTimeOffset.UtcNow };
            return Task.FromResult(Holds[index]);
        }

        public Task<AuthorityRetentionPurgeAuthorization> GetRetentionPurgeAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken) =>
            Authorizations.TryGetValue(retentionPurgeAuthorizationId, out var state) && state.OrganizationId == organizationId
                ? Task.FromResult(state)
                : throw new AuthorityClientException("NOT_FOUND", 404, false);

        /// <summary>
        /// BL-DOCSEC-01 DS-2a (review M1): when it returns true, the Authority refuses the holds read as it does for an offboarding case that no
        /// longer awaits its disposition or whose disposition evidence no longer holds (409 RETENTION_PURGE_AUTHORIZATION_CONFLICT).
        /// </summary>
        public Func<bool>? RefuseHoldReads { get; set; }

        /// <summary>Re-review N4/N6: how many times the worker read the Active holds (each read revalidates an offboarding case).</summary>
        public int HoldReadCount { get; private set; }

        public Task<IReadOnlyList<AuthorityRetentionLegalHold>> GetActiveLegalHoldsAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken)
        {
            HoldReadCount++;
            return RefuseHoldReads?.Invoke() == true
                ? throw new AuthorityClientException("RETENTION_PURGE_AUTHORIZATION_CONFLICT", 409, false)
                : Task.FromResult<IReadOnlyList<AuthorityRetentionLegalHold>>(Holds.Where(h => h.OrganizationId == organizationId && h.HoldStatusName == "Active").ToList());
        }

        public Task<AuthorityPurgeRecordResult> PurgeRecordContentAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, string categoryName, Guid expectedCommittedOperationId,
            IReadOnlyList<StagedContentItem> observedItems, IReadOnlyList<string> attachmentVersionRowsBase64, CancellationToken cancellationToken)
        {
            PurgeCalls.Add(formRecordId);
            var (keys, unverified) = VerifiedKeys(formRecordId, attachmentVersionRowsBase64);
            var authorization = RequireApproved(organizationId, retentionPurgeAuthorizationId, categoryName);
            if (!Records.TryGetValue(formRecordId, out var record) || record.OrganizationId != organizationId)
            {
                throw new AuthorityClientException("NOT_FOUND", 404, false);
            }

            if (PurgedRecords.Contains(formRecordId))
            {
                return Task.FromResult(new AuthorityPurgeRecordResult(formRecordId, true, 3, DateTimeOffset.UtcNow, keys, unverified));
            }

            RequireDisposable(authorization, record.FormDefinitionId, formRecordId);
            if (QuarantinedRecords.Contains(formRecordId))
            {
                throw new AuthorityClientException(AuthorityRetentionErrorCodes.RecordQuarantined, 409, false);
            }

            if (authorization.DispositionBasis == "RetentionPolicy"
                && (categoryName != "ArchivedRecords" || record.HeaderStatus != "Archived" || record.HeadCommittedOn >= Cutoff(authorization, categoryName)))
            {
                throw new AuthorityClientException(AuthorityRetentionErrorCodes.NotEligible, 409, false);
            }

            PurgedRecords.Add(formRecordId);
            return Task.FromResult(new AuthorityPurgeRecordResult(formRecordId, false, 3, DateTimeOffset.UtcNow, keys, unverified));
        }

        public Task<AuthorityDisposeFieldHistoryResult> DisposeFieldHistoryAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, Guid fieldDefinitionId, CancellationToken cancellationToken)
        {
            var authorization = RequireApproved(organizationId, retentionPurgeAuthorizationId, "PreEncryptionPlaintextHistory");
            RequireDisposable(authorization, Records[formRecordId].FormDefinitionId, formRecordId);
            return Task.FromResult(new AuthorityDisposeFieldHistoryResult(formRecordId, fieldDefinitionId, 3, Guid.CreateVersion7(), false));
        }

        public Task<AuthorityDisposeAttachmentVersionResult> DisposeAttachmentVersionAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, Guid fileAttachmentId, int attachmentVersionNumber,
            string attachmentVersionRowBase64, CancellationToken cancellationToken)
        {
            var (keys, _) = VerifiedKeys(formRecordId, [attachmentVersionRowBase64], (fileAttachmentId, attachmentVersionNumber));
            if (keys.Count != 1 || !keys[0].StartsWith($"documents/{organizationId:N}/{formRecordId:N}/{fileAttachmentId:N}/v{attachmentVersionNumber}-", StringComparison.Ordinal))
            {
                // Not the row the Authority accepted, or (C16-AIR2-N03) an accepted key outside the version's key space: nothing is recorded.
                throw new AuthorityClientException(AuthorityRetentionErrorCodes.NotEligible, 409, false);
            }

            var authorization = RequireApproved(organizationId, retentionPurgeAuthorizationId, "SoftDeletedAttachmentVersions");
            if (!Records.TryGetValue(formRecordId, out var record) || record.OrganizationId != organizationId)
            {
                throw new AuthorityClientException("NOT_FOUND", 404, false);
            }

            RequireDisposable(authorization, record.FormDefinitionId, formRecordId);
            if (CurrentVersions.Contains((fileAttachmentId, attachmentVersionNumber)))
            {
                throw new AuthorityClientException(AuthorityRetentionErrorCodes.NotEligible, 409, false); // never a version of the current head
            }

            var already = !DisposedVersions.Add((fileAttachmentId, attachmentVersionNumber));
            return Task.FromResult(new AuthorityDisposeAttachmentVersionResult(formRecordId, fileAttachmentId, attachmentVersionNumber, already, keys[0]));
        }

        private AuthorityRetentionPurgeAuthorization RequireApproved(Guid organizationId, Guid retentionPurgeAuthorizationId, string categoryName)
        {
            if (!Authorizations.TryGetValue(retentionPurgeAuthorizationId, out var authorization) || authorization.OrganizationId != organizationId)
            {
                throw new AuthorityClientException("NOT_FOUND", 404, false);
            }

            if (authorization.AuthorizationStatus != "Approved")
            {
                throw new AuthorityClientException(AuthorityRetentionErrorCodes.AuthorizationConflict, 409, false);
            }

            return authorization.CategoryNames.Contains(categoryName) ? authorization : throw new AuthorityClientException(AuthorityRetentionErrorCodes.OutOfScope, 409, false);
        }

        private void RequireDisposable(AuthorityRetentionPurgeAuthorization authorization, Guid formDefinitionId, Guid formRecordId)
        {
            if (authorization.ScopeKind == "Form" && authorization.FormDefinitionId != formDefinitionId)
            {
                throw new AuthorityClientException(AuthorityRetentionErrorCodes.OutOfScope, 409, false);
            }

            if (Holds.Any(h => h.OrganizationId == authorization.OrganizationId && h.HoldStatusName == "Active" && (h.HoldScopeName == "Organization"
                    || (h.HoldScopeName == "Form" && h.FormDefinitionId == formDefinitionId) || (h.HoldScopeName == "Record" && h.FormRecordId == formRecordId))))
            {
                throw new AuthorityClientException(AuthorityRetentionErrorCodes.LegalHoldActive, 409, false);
            }
        }

        private static DateTimeOffset Cutoff(AuthorityRetentionPurgeAuthorization authorization, string categoryName) =>
            authorization.Cutoffs.FirstOrDefault(c => c.CategoryName == categoryName)?.CutoffOn ?? DateTimeOffset.MinValue;
    }
}
