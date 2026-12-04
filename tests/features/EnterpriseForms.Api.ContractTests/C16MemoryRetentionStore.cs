using System.Reflection;
using EnterpriseForms.Application.Features.Organizations.Retention;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations.Retention;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C16: an in-memory <see cref="IRetentionStore"/> with the same candidate semantics as the PostgreSQL adapter for records, attachment
/// versions and resolved access requests (other categories have no population here). Dispositions delete the rows and record the item in one
/// step, exactly once per (run, category, entity) — the unique index of the real store is enforced.
/// </summary>
internal sealed class MemoryRetentionStore : IRetentionStore
{
    public sealed record RecordRow(Guid FormRecordId, Guid TenantId, Guid FormDefinitionId, string RecordStatus, DateTimeOffset ModifiedOn)
    {
        public string RecordStatus { get; set; } = RecordStatus;

        public Guid? ParentFormRecordId { get; init; }

        /// <summary>The accepted content operation the business row claims (the Authority verifies it).</summary>
        public Guid AcceptedOperationId { get; init; } = Guid.CreateVersion7();

        /// <summary>Content rows (values, revisions, groups) of the record; cleared by a purge.</summary>
        public int ContentRowCount { get; set; } = 5;
    }

    public sealed record VersionRow(Guid FileAttachmentVersionId, Guid FormRecordId, Guid TenantId, string StorageObjectKey, bool Current, DateTimeOffset ModifiedOn)
    {
        public Guid FileAttachmentId { get; init; }

        public int VersionNumber { get; init; }
    }

    /// <summary>Record ids whose business content deletion fails (a database error), for C16-AIR-08.</summary>
    public HashSet<Guid> FailingDeletes { get; } = [];

    public sealed record AccessRequestRow(Guid RecordAccessRequestId, Guid FormRecordId, Guid TenantId, DateTimeOffset ResolvedOn);

    public List<RecordRow> Records { get; } = [];

    public List<VersionRow> Versions { get; } = [];

    public List<AccessRequestRow> AccessRequests { get; } = [];

    public List<RetentionPolicy> Policies { get; } = [];

    public List<LegalHold> Holds { get; } = [];

    public List<RetentionPurgeProposal> Proposals { get; } = [];

    public List<RetentionPurgeApproval> Approvals { get; } = [];

    public List<RetentionPurgeRun> Runs { get; } = [];

    public List<RetentionDispositionItem> Items { get; } = [];

    public List<AuditEvent> Audit { get; } = [];

    /// <summary>Immutable evidence held outside the business tables the engine may touch (never decremented).</summary>
    public int ImmutableAuditEventCount { get; set; } = 7;

    private static T Clone<T>(T value) where T : class => (T)typeof(T).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(value, null)!;

    public Task<List<RetentionPolicy>> GetPoliciesAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(Policies.Where(p => p.TenantId == tenantId).Select(Clone).ToList());

    public Task<List<LegalHold>> GetHoldsAsync(Guid tenantId, bool activeOnly, CancellationToken cancellationToken) =>
        Task.FromResult(Holds.Where(h => h.TenantId == tenantId && (!activeOnly || h.HoldStatusName == LegalHoldStates.Active)).Select(Clone).ToList());

    public Task<List<RetentionPurgeProposal>> GetProposalsAsync(Guid tenantId, int limit, CancellationToken cancellationToken) => Task.FromResult(Proposals.Where(p => p.TenantId == tenantId).Select(Clone).ToList());

    public Task<List<RetentionPurgeApproval>> GetApprovalsAsync(Guid tenantId, IReadOnlyCollection<Guid> proposalIds, CancellationToken cancellationToken) =>
        Task.FromResult(Approvals.Where(a => a.TenantId == tenantId && proposalIds.Contains(a.RetentionPurgeProposalId)).ToList());

    public Task<List<RetentionPurgeRun>> GetRunsAsync(Guid tenantId, int limit, CancellationToken cancellationToken) => Task.FromResult(Runs.Where(r => r.TenantId == tenantId).Select(Clone).ToList());

    public Task<RetentionPurgeRun?> FindRunByOperationAsync(Guid dispositionOperationId, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.Where(r => r.DispositionOperationId == dispositionOperationId).Select(Clone).FirstOrDefault());

    public Task<List<(string Category, string Outcome, int Count)>> GetItemCountsAsync(Guid retentionPurgeRunId, CancellationToken cancellationToken) =>
        Task.FromResult(Items.Where(i => i.RetentionPurgeRunId == retentionPurgeRunId).GroupBy(i => (i.RetentionCategoryName, i.DispositionOutcomeName)).Select(g => (g.Key.RetentionCategoryName, g.Key.DispositionOutcomeName, g.Count())).ToList());

    public Task<List<RetentionDispositionItem>> GetItemsAsync(Guid tenantId, Guid retentionPurgeRunId, int limit, CancellationToken cancellationToken) =>
        Task.FromResult(Items.Where(i => i.TenantId == tenantId && i.RetentionPurgeRunId == retentionPurgeRunId).Take(limit).ToList());

    public Task<Dictionary<Guid, string>> GetUserDisplayNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) => Task.FromResult(new Dictionary<Guid, string>());

    public Task<Dictionary<Guid, string>> GetFormNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> formDefinitionIds, CancellationToken cancellationToken) =>
        Task.FromResult(formDefinitionIds.Where(f => Records.Any(r => r.TenantId == tenantId && r.FormDefinitionId == f)).ToDictionary(f => f, _ => "Form"));

    public Task<bool> RecordExistsAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken) => Task.FromResult(Records.Any(r => r.TenantId == tenantId && r.FormRecordId == formRecordId));

    public Task<int> CountAuditEventsAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(ImmutableAuditEventCount + Audit.Count(a => a.TenantId == tenantId));

    public Task SaveAsync(RetentionChangeSet change, CancellationToken cancellationToken)
    {
        foreach (var entity in change.Updated)
        {
            Replace(Policies, entity, (a, b) => a.RetentionPolicyId == b.RetentionPolicyId);
            Replace(Holds, entity, (a, b) => a.LegalHoldId == b.LegalHoldId);
            Replace(Proposals, entity, (a, b) => a.RetentionPurgeProposalId == b.RetentionPurgeProposalId);
            Replace(Runs, entity, (a, b) => a.RetentionPurgeRunId == b.RetentionPurgeRunId);
        }

        foreach (var entity in change.Added)
        {
            switch (entity)
            {
                case RetentionPolicy p: Policies.Add(Clone(p)); break;
                case LegalHold h: Holds.Add(Clone(h)); break;
                case RetentionPurgeProposal p: Proposals.Add(Clone(p)); break;
                case RetentionPurgeApproval a: Approvals.Add(a); break;
                case RetentionPurgeRun r:
                    if (Runs.Any(x => x.DispositionOperationId == r.DispositionOperationId))
                    {
                        throw new InvalidOperationException("duplicate disposition operation (unique index)");
                    }

                    Runs.Add(Clone(r));
                    break;
                case AuditEvent e: Audit.Add(e); break;
                default: throw new NotSupportedException(entity.GetType().Name);
            }
        }

        return Task.CompletedTask;
    }

    private static void Replace<T>(List<T> list, object entity, Func<T, T, bool> same) where T : class
    {
        if (entity is T typed)
        {
            var index = list.FindIndex(x => same(x, typed));
            list[index] = Clone(typed);
        }
    }

    public Task<RetentionPurgeRun?> TryLeaseNextRunAsync(string leaseOwner, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken cancellationToken)
    {
        var run = Runs.Where(r => r.DispositionBasisName == "RetentionPolicy" && (r.RunStatusName == RetentionPurgeRunStates.Queued || (r.RunStatusName == RetentionPurgeRunStates.Running && (r.RunLeaseExpiresOn == null || r.RunLeaseExpiresOn < now))))
            .OrderBy(r => r.RunQueuedOn).FirstOrDefault();
        if (run is null)
        {
            return Task.FromResult<RetentionPurgeRun?>(null);
        }

        run.RunStatusName = RetentionPurgeRunStates.Running;
        run.RunLeaseOwnerText = leaseOwner;
        run.RunLeaseExpiresOn = leaseUntil;
        run.RunStartedOn ??= now;
        run.RunAttemptCount++;
        return Task.FromResult<RetentionPurgeRun?>(Clone(run));
    }

    private bool Recorded(Guid runId, string category, Guid entity) => Items.Any(i => i.RetentionPurgeRunId == runId && i.RetentionCategoryName == category && i.DisposedEntityId == entity);

    public Task<List<RetentionRecordCandidate>> GetRecordCandidatesAsync(RetentionCandidateFilter filter, bool archivedOnly, Guid runId, string category, int limit, CancellationToken cancellationToken) =>
        Task.FromResult(Records.Where(r => r.TenantId == filter.TenantId && r.RecordStatus != "Deleted" && (archivedOnly ? r.RecordStatus == "Archived" : r.RecordStatus != "Archived")
                && (filter.Cutoff is null || r.ModifiedOn < filter.Cutoff) && (filter.FormDefinitionId is null || r.FormDefinitionId == filter.FormDefinitionId)
                && (filter.FormRecordId is null || r.FormRecordId == filter.FormRecordId) && !Recorded(runId, category, r.FormRecordId))
            .OrderBy(r => r.FormRecordId).Take(limit)
            .Select(r => new RetentionRecordCandidate(r.FormRecordId, r.FormDefinitionId, r.RecordStatus, Records.Any(c => c.ParentFormRecordId == r.FormRecordId && c.RecordStatus != "Deleted"), r.AcceptedOperationId)).ToList());

    public Task<List<RetentionAttachmentVersionCandidate>> GetAttachmentVersionCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken) =>
        Task.FromResult(Versions.Where(v => v.TenantId == filter.TenantId && !v.Current && (filter.Cutoff is null || v.ModifiedOn < filter.Cutoff)
                && Records.Any(r => r.FormRecordId == v.FormRecordId && r.RecordStatus != "Deleted")
                && !Items.Any(i => i.DisposedEntityId == v.FileAttachmentVersionId && (i.RetentionPurgeRunId == runId || i.DispositionOutcomeName == "Deleted")))
            .Take(limit).Select(v => new RetentionAttachmentVersionCandidate(v.FileAttachmentVersionId, v.FormRecordId, Records.Single(r => r.FormRecordId == v.FormRecordId).FormDefinitionId, v.StorageObjectKey, v.FileAttachmentId, v.VersionNumber)).ToList());

    public Task<List<RetentionJobCandidate>> GetImportJobCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken) => Task.FromResult(new List<RetentionJobCandidate>());

    public Task<List<RetentionJobCandidate>> GetExportJobCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken) => Task.FromResult(new List<RetentionJobCandidate>());

    public Task<List<RetentionAccessRequestCandidate>> GetAccessRequestCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken) =>
        Task.FromResult(AccessRequests.Where(q => q.TenantId == filter.TenantId && (filter.Cutoff is null || q.ResolvedOn < filter.Cutoff) && !Recorded(runId, "ResolvedAccessRequests", q.RecordAccessRequestId))
            .Take(limit).Select(q => new RetentionAccessRequestCandidate(q.RecordAccessRequestId, q.FormRecordId, Records.Single(r => r.FormRecordId == q.FormRecordId).FormDefinitionId)).ToList());

    public Task<List<RetentionPlaintextHistoryCandidate>> GetPlaintextHistoryCandidatesAsync(RetentionCandidateFilter filter, Guid runId, int limit, CancellationToken cancellationToken) => Task.FromResult(new List<RetentionPlaintextHistoryCandidate>());

    /// <summary>A stand-in for the canonical signed row: the record, attachment, version and object key as stored (the fake Authority compares them).</summary>
    public static string FakeRow(VersionRow v) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{v.FormRecordId:N}|{v.FileAttachmentId:N}|{v.VersionNumber}|{v.StorageObjectKey}"));

    public Task<List<RetentionAttachmentVersionRow>> GetAttachmentVersionRowsAsync(Guid tenantId, Guid formRecordId, Guid? fileAttachmentVersionId, CancellationToken cancellationToken) =>
        Task.FromResult(Versions.Where(v => v.TenantId == tenantId && v.FormRecordId == formRecordId && (fileAttachmentVersionId is null || v.FileAttachmentVersionId == fileAttachmentVersionId))
            .Select(v => new RetentionAttachmentVersionRow(v.FileAttachmentVersionId, FakeRow(v), v.StorageObjectKey)).ToList());

    /// <summary>C16-AIR-R08: failed business disposals per (run, category, entity).</summary>
    public Dictionary<(Guid, string, Guid), int> ItemFailures { get; } = [];

    public Task<int> RecordItemFailureAsync(Guid tenantId, Guid retentionPurgeRunId, string categoryName, Guid entityId, DateTimeOffset failedOn, CancellationToken cancellationToken)
    {
        var key = (retentionPurgeRunId, categoryName, entityId);
        ItemFailures[key] = ItemFailures.GetValueOrDefault(key) + 1;
        return Task.FromResult(ItemFailures[key]);
    }

    public Task DeleteRecordContentAsync(Guid tenantId, Guid formRecordId, RetentionDispositionItem item, CancellationToken cancellationToken)
    {
        if (FailingDeletes.Contains(formRecordId))
        {
            throw new InvalidOperationException("simulated database error (the transaction rolls back; nothing is recorded)");
        }

        AddItem(item);
        var record = Records.Single(r => r.TenantId == tenantId && r.FormRecordId == formRecordId);
        record.ContentRowCount = 0;
        record.RecordStatus = "Deleted";
        Versions.RemoveAll(v => v.TenantId == tenantId && v.FormRecordId == formRecordId);
        return Task.CompletedTask;
    }

    public Task DeletePlaintextHistoryAsync(Guid tenantId, Guid formRecordId, Guid fieldDefinitionId, long beforeContentRevision, RetentionDispositionItem item, CancellationToken cancellationToken)
    {
        AddItem(item);
        return Task.CompletedTask;
    }

    public Task DeleteImportJobMetadataAsync(Guid tenantId, Guid importJobId, RetentionDispositionItem item, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task DeleteExportJobMetadataAsync(Guid tenantId, Guid exportJobId, RetentionDispositionItem item, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task DeleteAccessRequestAsync(Guid tenantId, Guid recordAccessRequestId, RetentionDispositionItem item, CancellationToken cancellationToken)
    {
        AddItem(item);
        AccessRequests.RemoveAll(q => q.TenantId == tenantId && q.RecordAccessRequestId == recordAccessRequestId);
        return Task.CompletedTask;
    }

    public Task RecordItemAsync(RetentionDispositionItem item, CancellationToken cancellationToken)
    {
        AddItem(item);
        return Task.CompletedTask;
    }

    // ---- C17-M4: offboarding-only classes ----

    public sealed record MigrationJobRow(Guid MigrationImportJobId, Guid TenantId, List<string> ObjectKeys)
    {
        /// <summary>Records the job's provenance rows still reference (cleared by the provenance disposal).</summary>
        public List<Guid> ProvenanceRecordIds { get; init; } = [];
    }

    public List<(Guid FormDefinitionId, Guid TenantId)> Forms { get; } = [];

    public List<MigrationJobRow> MigrationJobs { get; } = [];

    public List<(Guid UserId, Guid TenantId)> Users { get; } = [];

    public List<(Guid TeamId, Guid TenantId)> Teams { get; } = [];

    public HashSet<Guid> SettingsTenants { get; } = [];

    /// <summary>C17 re-review R-6: tenants with operational rows (duplicate-key material, abandonment checks, command operations).</summary>
    public HashSet<Guid> OperationalTenants { get; } = [];

    /// <summary>C17 re-review R-6: tenant rows (kept and reported) and security incidents (kept and reported).</summary>
    public HashSet<Guid> TenantRows { get; } = [];

    public List<(Guid SecurityIncidentId, Guid TenantId)> Incidents { get; } = [];

    /// <summary>Users reduced to their identifiers (personal fields erased).</summary>
    public HashSet<Guid> ErasedUsers { get; } = [];

    /// <summary>Entities whose disposal the database refuses (retained rows reference them).</summary>
    public HashSet<Guid> BlockedEntities { get; } = [];

    public Task<List<RetentionOffboardingCandidate>> GetOffboardingCandidatesAsync(Guid tenantId, string category, Guid runId, int limit, CancellationToken cancellationToken)
    {
        IEnumerable<RetentionOffboardingCandidate> candidates = category switch
        {
            RetentionCategories.ImportedRecordProvenance => MigrationJobs.Where(j => j.TenantId == tenantId && j.ProvenanceRecordIds.Count > 0)
                .Select(j => new RetentionOffboardingCandidate(j.MigrationImportJobId, "MigrationImportJob", Records.Where(r => j.ProvenanceRecordIds.Contains(r.FormRecordId)).Select(r => r.FormDefinitionId).Distinct().ToList(), [.. j.ProvenanceRecordIds], [])),
            RetentionCategories.MigrationImportJobs => MigrationJobs.Where(j => j.TenantId == tenantId)
                .Select(j => new RetentionOffboardingCandidate(j.MigrationImportJobId, "MigrationImportJob", [], [.. j.ProvenanceRecordIds], [.. j.ObjectKeys])),
            RetentionCategories.FormDefinitions => Forms.Where(f => f.TenantId == tenantId).Select(f => new RetentionOffboardingCandidate(f.FormDefinitionId, "FormDefinition", [f.FormDefinitionId],
                Records.Where(r => r.FormDefinitionId == f.FormDefinitionId && r.RecordStatus != "Deleted").Select(r => r.FormRecordId).ToList(), [])),
            RetentionCategories.OrganizationSettings => SettingsTenants.Contains(tenantId) ? [new RetentionOffboardingCandidate(tenantId, "Organization", [], [], [])] : [],
            RetentionCategories.OperationalRecords => OperationalTenants.Contains(tenantId) ? [new RetentionOffboardingCandidate(tenantId, "Organization", [], [], [])] : [],
            RetentionCategories.OrganizationRecord => TenantRows.Contains(tenantId) ? [new RetentionOffboardingCandidate(tenantId, "Tenant", [], [], [])] : [],
            RetentionCategories.SecurityIncidents => Incidents.Where(i => i.TenantId == tenantId).Select(i => new RetentionOffboardingCandidate(i.SecurityIncidentId, "SecurityIncident", [], [], [])),
            RetentionCategories.RetentionAdministration => Proposals.Where(p => p.TenantId == tenantId).Select(p => new RetentionOffboardingCandidate(p.RetentionPurgeProposalId, "RetentionPurgeProposal", [], [], []))
                .Concat(Runs.Where(r => r.TenantId == tenantId).Select(r => new RetentionOffboardingCandidate(r.RetentionPurgeRunId, "RetentionPurgeRun", [], [], []))),
            RetentionCategories.DirectoryPersonalData => Users.Where(u => u.TenantId == tenantId).Select(u => new RetentionOffboardingCandidate(u.UserId, "User", [], [], []))
                .Concat(Teams.Where(t => t.TenantId == tenantId).Select(t => new RetentionOffboardingCandidate(t.TeamId, "Team", [], [], []))),
            RetentionCategories.DirectoryIdentifiers => Users.Where(u => u.TenantId == tenantId).Select(u => new RetentionOffboardingCandidate(u.UserId, "User", [], [], [])),
            RetentionCategories.RetentionPoliciesAndReleasedHolds => Policies.Where(p => p.TenantId == tenantId).Select(p => new RetentionOffboardingCandidate(p.RetentionPolicyId, "RetentionPolicy", [], [], []))
                .Concat(Holds.Where(h => h.TenantId == tenantId).Select(h => new RetentionOffboardingCandidate(h.LegalHoldId, "LegalHold", h.FormDefinitionId is { } f ? [f] : [], h.FormRecordId is { } r ? [r] : [], [],
                    h.HoldStatusName == LegalHoldStates.Active))),
            _ => throw new ArgumentOutOfRangeException(nameof(category)),
        };
        return Task.FromResult(candidates.Where(c => !Recorded(runId, category, c.EntityId)).OrderBy(c => c.EntityId).Take(limit).ToList());
    }

    public Task DisposeOffboardingEntityAsync(Guid tenantId, string category, RetentionOffboardingCandidate candidate, RetentionDispositionItem item, CancellationToken cancellationToken)
    {
        if (BlockedEntities.Contains(candidate.EntityId))
        {
            throw new RetentionDisposalBlockedException("REFERENCED_BY_RETAINED_ROWS");
        }

        AddItem(item);
        switch (category)
        {
            case RetentionCategories.ImportedRecordProvenance:
                MigrationJobs.Single(j => j.MigrationImportJobId == candidate.EntityId).ProvenanceRecordIds.Clear();
                break;
            case RetentionCategories.MigrationImportJobs:
                MigrationJobs.RemoveAll(j => j.MigrationImportJobId == candidate.EntityId);
                break;
            case RetentionCategories.FormDefinitions:
                Forms.RemoveAll(f => f.FormDefinitionId == candidate.EntityId);
                Records.RemoveAll(r => r.FormDefinitionId == candidate.EntityId && r.RecordStatus == "Deleted"); // the purged shells go with the form
                break;
            case RetentionCategories.OrganizationSettings:
                SettingsTenants.Remove(tenantId);
                break;
            case RetentionCategories.OperationalRecords:
                OperationalTenants.Remove(tenantId);
                break;
            case RetentionCategories.DirectoryPersonalData when candidate.EntityTypeName == "Team":
                Teams.RemoveAll(t => t.TeamId == candidate.EntityId);
                break;
            case RetentionCategories.DirectoryPersonalData:
                ErasedUsers.Add(candidate.EntityId); // the id and sign-in subject stay
                break;
            case RetentionCategories.RetentionPoliciesAndReleasedHolds:
                Policies.RemoveAll(p => p.RetentionPolicyId == candidate.EntityId);
                Holds.RemoveAll(h => h.LegalHoldId == candidate.EntityId && h.HoldStatusName == LegalHoldStates.Released);
                break;
        }

        return Task.CompletedTask;
    }

    private void AddItem(RetentionDispositionItem item)
    {
        if (Recorded(item.RetentionPurgeRunId, item.RetentionCategoryName, item.DisposedEntityId))
        {
            throw new InvalidOperationException("duplicate disposition item (unique index)");
        }

        Items.Add(item);
    }
}
