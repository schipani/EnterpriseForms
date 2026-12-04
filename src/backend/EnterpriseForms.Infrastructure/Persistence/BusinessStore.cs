using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.RelatedForms;
using EnterpriseForms.Domain.Features.SecurityOperations;
using EnterpriseForms.Domain.Features.Sharing;
using EnterpriseForms.Domain.Features.Teams;
using EnterpriseForms.Domain.Features.UserPreferences;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace EnterpriseForms.Infrastructure.Persistence;

public sealed class BusinessStore(IDbContextFactory<BusinessDbContext> contextFactory, TimeProvider clock) : IBusinessStore
{
    public async Task<IBusinessScope> BeginScopeAsync(CancellationToken cancellationToken)
    {
        var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            return new BusinessScope(context, transaction, clock);
        }
        catch
        {
            // PX-C14-1: BeginTransactionAsync opens the connection before it can fail (an already cancelled request token is checked
            // only after a pooled connection has been rented), and no caller owns the context yet. Without this the connection was
            // never returned to the pool and accumulated until PostgreSQL refused connections (53300).
            await context.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class BusinessScope(BusinessDbContext context, IDbContextTransaction transaction, TimeProvider clock) : IBusinessScope
    {
        private bool committed;

        public async Task EnsureTenantAndUserProjectionAsync(Guid tenantId, Guid userId, string issuerUri, string subjectIdentifier, string displayName, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            var tenant = await context.Tenants.AsNoTracking().Where(t => t.TenantId == tenantId).Select(t => t.TenantLifecycleStatus).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (tenant is null)
            {
                context.Tenants.Add(new Tenant { TenantId = tenantId, TenantName = "organization " + tenantId.ToString("N")[..8], TenantLifecycleStatus = "Active", CreatedOn = now, ModifiedOn = now });
            }
            else if (tenant == Tenant.OffboardedStatus)
            {
                return; // C17 re-review R-5: the erased directory is never re-filled from the identity provider
            }

            var user = await context.Users.FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken).ConfigureAwait(false);
            if (user is null)
            {
                context.Users.Add(new User { UserId = userId, TenantId = tenantId, ExternalIssuerUri = issuerUri, ExternalSubjectIdentifier = subjectIdentifier, DisplayName = displayName, IdentityDisplayName = displayName, EmailAddress = string.Empty, IsActive = true, CreatedOn = now, ModifiedOn = now });
            }
            else if (!string.IsNullOrWhiteSpace(displayName))
            {
                // The identity provider's name is always recorded; the shown name follows it unless a profile edit overrides it.
                if (user.IdentityDisplayName != displayName)
                {
                    user.IdentityDisplayName = displayName;
                    user.ModifiedOn = now;
                }

                if (!user.IsDisplayNameOverridden && user.DisplayName != displayName)
                {
                    user.DisplayName = displayName;
                    user.ModifiedOn = now;
                }
            }
        }

        public async Task RecordUserSignInAsync(Guid tenantId, Guid userId, DateTimeOffset signedInOn, CancellationToken cancellationToken)
        {
            var user = context.Users.Local.FirstOrDefault(u => u.UserId == userId && u.TenantId == tenantId)
                       ?? await context.Users.FirstOrDefaultAsync(u => u.UserId == userId && u.TenantId == tenantId, cancellationToken).ConfigureAwait(false);
            if (user is not null && !await OffboardedAsync(tenantId, cancellationToken).ConfigureAwait(false))
            {
                user.LastSignedInOn = signedInOn;
            }
        }

        public Task<User?> FindUserAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
            context.Users.FirstOrDefaultAsync(u => u.TenantId == tenantId && u.UserId == userId && u.IsActive, cancellationToken);

        /// <summary>C17 re-review R-5: offboarding erased the organization's directory (see <see cref="Tenant.OffboardedStatus"/>).</summary>
        private Task<bool> OffboardedAsync(Guid tenantId, CancellationToken cancellationToken) =>
            context.Tenants.AsNoTracking().AnyAsync(t => t.TenantId == tenantId && t.TenantLifecycleStatus == Tenant.OffboardedStatus, cancellationToken);

        public async Task TouchPresenceAsync(Guid tenantId, Guid userId, DateTimeOffset heartbeatOn, DateTimeOffset interactionOn, CancellationToken cancellationToken)
        {
            if (await OffboardedAsync(tenantId, cancellationToken).ConfigureAwait(false))
            {
                return; // no presence row is written again for an offboarded organization (C17 re-review R-5)
            }

            var id = Guid.CreateVersion7();
            // One atomic upsert (parallel tabs cannot collide); the interaction time only moves forward and a repeat within 10 seconds writes nothing.
            await context.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO user_presences (user_presence_id, tenant_id, user_id, last_heartbeat_on, last_interaction_on, presence_modified_on)
                VALUES ({id}, {tenantId}, {userId}, {heartbeatOn}, {interactionOn}, {heartbeatOn})
                ON CONFLICT (user_id) DO UPDATE SET
                    last_heartbeat_on = EXCLUDED.last_heartbeat_on,
                    last_interaction_on = GREATEST(user_presences.last_interaction_on, EXCLUDED.last_interaction_on),
                    presence_modified_on = EXCLUDED.presence_modified_on
                WHERE user_presences.tenant_id = EXCLUDED.tenant_id
                  AND (user_presences.last_heartbeat_on IS NULL
                       OR user_presences.last_heartbeat_on < EXCLUDED.last_heartbeat_on - interval '10 seconds'
                       OR user_presences.last_interaction_on IS NULL
                       OR user_presences.last_interaction_on < EXCLUDED.last_interaction_on)", cancellationToken).ConfigureAwait(false);
        }

        public async Task ClearPresenceAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE user_presences SET last_heartbeat_on = NULL, presence_modified_on = {clock.GetUtcNow()} WHERE user_id = {userId} AND tenant_id = {tenantId}", cancellationToken).ConfigureAwait(false);

        public async Task<List<UserPresenceSnapshot>> GetPresenceAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
        {
            var ids = userIds.ToList();
            return await (from u in context.Users.AsNoTracking()
                          where u.TenantId == tenantId && ids.Contains(u.UserId)
                          join p in context.UserPresences.AsNoTracking() on u.UserId equals p.UserId into joined
                          from p in joined.DefaultIfEmpty()
                          select new UserPresenceSnapshot(u.UserId, p == null ? null : p.LastHeartbeatOn, p == null ? null : p.LastInteractionOn)).ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        public Task<List<User>> GetUsersAsync(Guid tenantId, CancellationToken cancellationToken) =>
            context.Users.AsNoTracking().Where(u => u.TenantId == tenantId && u.IsActive).OrderBy(u => u.DisplayName).ToListAsync(cancellationToken);

        public void AddFormDefinition(FormDefinition definition, FormVersion? version, IEnumerable<FieldDefinition> fields)
        {
            context.FormDefinitions.Add(definition);
            if (version is not null)
            {
                context.FormVersions.Add(version);
            }

            context.FieldDefinitions.AddRange(fields);
        }

        public Task<FormDefinition?> FindFormDefinitionAsync(Guid tenantId, Guid formDefinitionId, CancellationToken cancellationToken) =>
            context.FormDefinitions.FirstOrDefaultAsync(f => f.TenantId == tenantId && f.FormDefinitionId == formDefinitionId, cancellationToken);

        public Task<FormDefinition?> LockFormDefinitionAsync(Guid tenantId, Guid formDefinitionId, CancellationToken cancellationToken) =>
            context.FormDefinitions.FromSqlInterpolated($"SELECT * FROM form_definitions WHERE tenant_id = {tenantId} AND form_definition_id = {formDefinitionId} FOR UPDATE")
                .AsTracking().FirstOrDefaultAsync(cancellationToken);

        public Task<List<FormDefinition>> GetFormDefinitionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
            context.FormDefinitions.AsNoTracking().Where(f => f.TenantId == tenantId && f.LifecycleStatus != "Deleted").OrderBy(f => f.FormDefinitionName).ToListAsync(cancellationToken);

        public Task<List<FormDefinitionTranslation>> GetFormDefinitionTranslationsAsync(Guid tenantId, IReadOnlyCollection<Guid> formDefinitionIds, CancellationToken cancellationToken) =>
            formDefinitionIds.Count == 0
                ? Task.FromResult(new List<FormDefinitionTranslation>())
                : context.Set<FormDefinitionTranslation>().Where(t => t.TenantId == tenantId && formDefinitionIds.Contains(t.FormDefinitionId) && t.TranslationRemovedOn == null)
                    .OrderBy(t => t.FormDefinitionId).ThenBy(t => t.LanguageCode).ToListAsync(cancellationToken);

        public void AddFormDefinitionTranslation(FormDefinitionTranslation translation) => context.Set<FormDefinitionTranslation>().Add(translation);

        public Task<FieldDefinition?> FindFieldDefinitionAsync(Guid formDefinitionId, Guid fieldDefinitionId, CancellationToken cancellationToken) =>
            context.FieldDefinitions.FirstOrDefaultAsync(f => f.FormDefinitionId == formDefinitionId && f.FieldDefinitionId == fieldDefinitionId, cancellationToken);

        public Task<List<FieldDefinition>> GetFieldDefinitionsAsync(Guid formDefinitionId, CancellationToken cancellationToken) =>
            context.FieldDefinitions.AsNoTracking().Where(f => f.FormDefinitionId == formDefinitionId).OrderBy(f => f.FieldKey).ToListAsync(cancellationToken);

        public void AddFieldDefinition(FieldDefinition field) => context.FieldDefinitions.Add(field);

        public Task<List<FieldOption>> GetFieldOptionsAsync(Guid formDefinitionId, CancellationToken cancellationToken) =>
            context.FieldOptions.Where(o => context.FieldDefinitions.Any(f => f.FormDefinitionId == formDefinitionId && f.FieldDefinitionId == o.FieldDefinitionId)).OrderBy(o => o.OptionSortOrder).ThenBy(o => o.OptionKey).ToListAsync(cancellationToken);

        public void AddFieldOption(FieldOption fieldOption) => context.FieldOptions.Add(fieldOption);

        public Task<List<GroupDefinition>> GetGroupDefinitionsAsync(Guid formDefinitionId, CancellationToken cancellationToken) =>
            context.GroupDefinitions.AsNoTracking().Where(g => g.FormDefinitionId == formDefinitionId).OrderBy(g => g.GroupKey).ToListAsync(cancellationToken);

        public void AddGroupDefinition(GroupDefinition group) => context.GroupDefinitions.Add(group);

        public Task<List<OptionList>> GetOptionListsAsync(Guid tenantId, CancellationToken cancellationToken) =>
            context.OptionLists.AsNoTracking().Where(l => l.TenantId == tenantId).OrderBy(l => l.OptionListName).ToListAsync(cancellationToken);

        public Task<OptionList?> FindOptionListAsync(Guid tenantId, Guid optionListId, CancellationToken cancellationToken) =>
            context.OptionLists.FirstOrDefaultAsync(l => l.TenantId == tenantId && l.OptionListId == optionListId, cancellationToken);

        public Task<List<OptionListItem>> GetOptionListItemsAsync(Guid optionListId, CancellationToken cancellationToken) =>
            context.OptionListItems.Where(i => i.OptionListId == optionListId).OrderBy(i => i.OptionSortOrder).ThenBy(i => i.OptionKey).ToListAsync(cancellationToken);

        public Task<List<OptionListItem>> GetOptionListItemsAsync(IReadOnlyCollection<Guid> optionListIds, CancellationToken cancellationToken) =>
            context.OptionListItems.AsNoTracking().Where(i => optionListIds.Contains(i.OptionListId)).OrderBy(i => i.OptionSortOrder).ThenBy(i => i.OptionKey).ToListAsync(cancellationToken);

        public async Task<Dictionary<Guid, int>> CountFieldsPerOptionListAsync(IReadOnlyCollection<Guid> optionListIds, CancellationToken cancellationToken) =>
            (await context.FieldDefinitions.AsNoTracking().Where(f => f.OptionListId != null && optionListIds.Contains(f.OptionListId.Value)).GroupBy(f => f.OptionListId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(x => x.Key, x => x.Count);

        public void AddOptionList(OptionList optionList) => context.OptionLists.Add(optionList);

        public void AddOptionListItem(OptionListItem item) => context.OptionListItems.Add(item);

        public Task<List<FieldConcept>> GetFieldConceptsAsync(Guid tenantId, CancellationToken cancellationToken) =>
            context.FieldConcepts.AsNoTracking().Where(c => c.TenantId == tenantId).OrderBy(c => c.ConceptDisplayName).ThenBy(c => c.ConceptKey).ToListAsync(cancellationToken);

        public Task<FieldConcept?> FindFieldConceptAsync(Guid tenantId, Guid fieldConceptId, CancellationToken cancellationToken) =>
            context.FieldConcepts.FirstOrDefaultAsync(c => c.TenantId == tenantId && c.FieldConceptId == fieldConceptId, cancellationToken);

        public Task<List<FieldDefinition>> GetFieldsMappedToConceptsAsync(Guid tenantId, IReadOnlyCollection<Guid> fieldConceptIds, CancellationToken cancellationToken) =>
            context.FieldDefinitions.AsNoTracking()
                .Where(f => f.FieldConceptId != null && fieldConceptIds.Contains(f.FieldConceptId.Value)
                            && context.FormDefinitions.Any(d => d.FormDefinitionId == f.FormDefinitionId && d.TenantId == tenantId))
                .ToListAsync(cancellationToken);

        public void AddFieldConcept(FieldConcept concept) => context.FieldConcepts.Add(concept);

        public Task<FormVersion?> FindFormVersionAsync(Guid formVersionId, CancellationToken cancellationToken) =>
            context.FormVersions.AsNoTracking().FirstOrDefaultAsync(v => v.FormVersionId == formVersionId, cancellationToken);

        public Task<List<FormVersion>> GetFormVersionSummariesAsync(IReadOnlyCollection<Guid> formVersionIds, CancellationToken cancellationToken) =>
            context.FormVersions.AsNoTracking().Where(v => formVersionIds.Contains(v.FormVersionId))
                .Select(v => new FormVersion { FormVersionId = v.FormVersionId, FormDefinitionId = v.FormDefinitionId, VersionNumber = v.VersionNumber, LayoutSchemaVersion = v.LayoutSchemaVersion, LayoutJson = string.Empty, ChangeReason = v.ChangeReason, RestoredFromFormVersionId = v.RestoredFromFormVersionId, PublishedOn = v.PublishedOn, PublishedByUserId = v.PublishedByUserId })
                .ToListAsync(cancellationToken);

        public Task<List<FormVersion>> GetFormVersionsAsync(Guid formDefinitionId, CancellationToken cancellationToken) =>
            context.FormVersions.AsNoTracking().Where(v => v.FormDefinitionId == formDefinitionId).OrderByDescending(v => v.VersionNumber).ToListAsync(cancellationToken);

        public void AddFormVersion(FormVersion version) => context.FormVersions.Add(version);

        public Task<FormDraft?> FindDraftAsync(Guid formDefinitionId, CancellationToken cancellationToken) =>
            context.FormDrafts.FirstOrDefaultAsync(d => d.FormDefinitionId == formDefinitionId, cancellationToken);

        public async Task<HashSet<Guid>> GetFormDefinitionIdsWithDraftAsync(IReadOnlyCollection<Guid> formDefinitionIds, CancellationToken cancellationToken) =>
            (await context.FormDrafts.AsNoTracking().Where(d => formDefinitionIds.Contains(d.FormDefinitionId)).Select(d => d.FormDefinitionId).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();

        public void AddDraft(FormDraft draft) => context.FormDrafts.Add(draft);

        public Task<List<FormRelationshipDefinition>> GetRelationshipDefinitionsAsync(Guid tenantId, Guid? parentFormDefinitionId, CancellationToken cancellationToken) =>
            context.FormRelationshipDefinitions.AsNoTracking().Where(r => r.TenantId == tenantId && (parentFormDefinitionId == null || r.ParentFormDefinitionId == parentFormDefinitionId)).OrderBy(r => r.RelationshipDefinitionKey).ToListAsync(cancellationToken);

        public Task<FormRelationshipDefinition?> FindRelationshipDefinitionAsync(Guid tenantId, Guid formRelationshipDefinitionId, CancellationToken cancellationToken) =>
            context.FormRelationshipDefinitions.FirstOrDefaultAsync(r => r.TenantId == tenantId && r.FormRelationshipDefinitionId == formRelationshipDefinitionId, cancellationToken);

        public void AddRelationshipDefinition(FormRelationshipDefinition definition) => context.FormRelationshipDefinitions.Add(definition);

        public Task<List<FormRecordRelationship>> GetActiveChildLinksAsync(Guid parentFormRecordId, Guid formRelationshipDefinitionId, CancellationToken cancellationToken) =>
            context.FormRecordRelationships.Where(l => l.ParentFormRecordId == parentFormRecordId && l.FormRelationshipDefinitionId == formRelationshipDefinitionId && l.LinkLifecycleState == "Active").OrderBy(l => l.ListSortOrder).ThenBy(l => l.LinkCreatedOn).ToListAsync(cancellationToken);

        public Task<FormRecordRelationship?> FindActiveChildLinkAsync(Guid childFormRecordId, CancellationToken cancellationToken) =>
            context.FormRecordRelationships.FirstOrDefaultAsync(l => l.ChildFormRecordId == childFormRecordId && l.LinkLifecycleState == "Active", cancellationToken);

        public void AddChildLink(FormRecordRelationship link) => context.FormRecordRelationships.Add(link);

        public Task<FormRecord?> FindFormRecordAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken) =>
            context.FormRecords.FirstOrDefaultAsync(r => r.TenantId == tenantId && r.FormRecordId == formRecordId, cancellationToken);

        public async Task<bool> ProjectAcceptedHeadAsync(Guid tenantId, Guid formRecordId, long acceptedContentRevision, Guid? acceptedOperationId, CancellationToken cancellationToken)
        {
            if (acceptedOperationId is { } operation && acceptedContentRevision > 0)
            {
                // Same rule as FormRecord.RecordAcceptedContent, evaluated atomically by PostgreSQL.
                return await context.FormRecords
                    .Where(r => r.TenantId == tenantId && r.FormRecordId == formRecordId
                                && (r.RecordRevision < acceptedContentRevision || (r.RecordRevision == acceptedContentRevision && r.AcceptedContentChangeOperationId != operation)))
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.RecordRevision, acceptedContentRevision).SetProperty(r => r.AcceptedContentChangeOperationId, (Guid?)operation), cancellationToken)
                    .ConfigureAwait(false) > 0;
            }

            if (acceptedOperationId is null && acceptedContentRevision == 0)
            {
                // "No accepted content": only while nothing accepted is projected (a creation still in flight keeps revision 1 until its commit is projected).
                return await context.FormRecords
                    .Where(r => r.TenantId == tenantId && r.FormRecordId == formRecordId && r.AcceptedContentChangeOperationId == null && r.RecordRevision > 0 && r.RecordRevision <= 1)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.RecordRevision, 0L), cancellationToken)
                    .ConfigureAwait(false) > 0;
            }

            return false;
        }

        public async Task<bool> ProjectLifecycleAsync(Guid tenantId, Guid formRecordId, long atContentRevision, string recordStatus, DateTimeOffset? submittedOn, CancellationToken cancellationToken) =>
            await context.FormRecords
                .Where(r => r.TenantId == tenantId && r.FormRecordId == formRecordId && r.RecordRevision == atContentRevision && (r.RecordStatus != recordStatus || r.SubmittedOn != submittedOn))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.RecordStatus, recordStatus).SetProperty(r => r.SubmittedOn, submittedOn), cancellationToken)
                .ConfigureAwait(false) > 0;

        public Task<int> CountInFlightUploadSessionsAsync(Guid tenantId, Guid formRecordId, DateTimeOffset notBefore, CancellationToken cancellationToken) =>
            context.UploadSessions.CountAsync(s => s.TenantId == tenantId && s.FormRecordId == formRecordId
                && (s.SessionState == UploadSessionStates.Open || s.SessionState == UploadSessionStates.Completed || s.SessionState == UploadSessionStates.Processed)
                && s.SessionModifiedOn >= notBefore, cancellationToken);

        public Task<List<FormRecord>> GetFormRecordsAsync(Guid tenantId, IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
            context.FormRecords.AsNoTracking().Where(r => r.TenantId == tenantId && formRecordIds.Contains(r.FormRecordId)).ToListAsync(cancellationToken);

        public void AddFormRecord(FormRecord record) => context.FormRecords.Add(record);

        public Task<FormRecordCreationAttempt?> FindCreationAttemptAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken) =>
            context.FormRecordCreationAttempts.AsNoTracking().FirstOrDefaultAsync(a => a.TenantId == tenantId && a.FormRecordId == formRecordId, cancellationToken);

        public async Task<bool> TryAddCreationAttemptAsync(FormRecordCreationAttempt attempt, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(attempt);
            // Parameterized; ON CONFLICT keeps the first attempt's fingerprint when two identical requests race.
            var inserted = await context.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO form_record_creation_attempts
                (form_record_creation_attempt_id, tenant_id, form_record_id, creation_request_fingerprint, fingerprint_key_envelope_json, created_on, created_by_user_id)
                VALUES ({attempt.FormRecordCreationAttemptId}, {attempt.TenantId}, {attempt.FormRecordId}, {attempt.CreationRequestFingerprint}, {attempt.FingerprintKeyEnvelopeJson}, {attempt.CreatedOn}, {attempt.CreatedByUserId})
                ON CONFLICT (tenant_id, form_record_id) DO NOTHING", cancellationToken).ConfigureAwait(false);
            return inserted == 1;
        }

        public void StageCandidate(FormRecordRevision headerRevision, IEnumerable<ISignedContentRow> rows)
        {
            context.FormRecordRevisions.Add(headerRevision);
            foreach (var row in rows)
            {
                switch (row)
                {
                    case FieldStringValue v: context.FieldStringValues.Add(v); break;
                    case FieldIntegerValue v: context.FieldIntegerValues.Add(v); break;
                    case FieldDecimalValue v: context.FieldDecimalValues.Add(v); break;
                    case FieldDateValue v: context.FieldDateValues.Add(v); break;
                    case FieldDateTimeValue v: context.FieldDateTimeValues.Add(v); break;
                    case FieldGuidValue v: context.FieldGuidValues.Add(v); break;
                    case FieldEncryptedValue v: context.FieldEncryptedValues.Add(v); break;
                    case FieldBooleanValue v: context.FieldBooleanValues.Add(v); break;
                    case FieldOptionValue v: context.FieldOptionValues.Add(v); break;
                    case FileAttachmentVersion v: context.FileAttachmentVersions.Add(v); break; // per-operation immutable copy (B-05)
                    case FormRecordGroupRevision g: context.FormRecordGroupRevisions.Add(g); break; // per-operation immutable occurrence copy (Phase C3)
                    default: throw new InvalidOperationException("unsupported signed row type " + row.GetType().Name);
                }
            }
        }

        public Task<FormRecordRevision?> FindStagedHeaderAsync(Guid formRecordId, Guid contentChangeOperationId, CancellationToken cancellationToken) =>
            context.FormRecordRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.FormRecordId == formRecordId && r.ContentChangeOperationId == contentChangeOperationId, cancellationToken);

        public async Task<List<ISignedContentRow>> GetStagedRowsAsync(Guid formRecordId, Guid contentChangeOperationId, CancellationToken cancellationToken)
        {
            var rows = new List<ISignedContentRow>();
            rows.AddRange(await context.FieldStringValues.AsNoTracking().Where(v => v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId).ToListAsync(cancellationToken).ConfigureAwait(false));
            rows.AddRange(await context.FieldIntegerValues.AsNoTracking().Where(v => v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId).ToListAsync(cancellationToken).ConfigureAwait(false));
            rows.AddRange(await context.FieldDecimalValues.AsNoTracking().Where(v => v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId).ToListAsync(cancellationToken).ConfigureAwait(false));
            rows.AddRange(await context.FieldDateValues.AsNoTracking().Where(v => v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId).ToListAsync(cancellationToken).ConfigureAwait(false));
            rows.AddRange(await context.FieldDateTimeValues.AsNoTracking().Where(v => v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId).ToListAsync(cancellationToken).ConfigureAwait(false));
            rows.AddRange(await context.FieldGuidValues.AsNoTracking().Where(v => v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId).ToListAsync(cancellationToken).ConfigureAwait(false));
            rows.AddRange(await context.FieldEncryptedValues.AsNoTracking().Where(v => v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId).ToListAsync(cancellationToken).ConfigureAwait(false));
            rows.AddRange(await context.FieldBooleanValues.AsNoTracking().Where(v => v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId).ToListAsync(cancellationToken).ConfigureAwait(false));
            rows.AddRange(await context.FieldOptionValues.AsNoTracking().Where(v => v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId).ToListAsync(cancellationToken).ConfigureAwait(false));
            rows.AddRange(await context.FormRecordGroupRevisions.AsNoTracking().Where(g => g.FormRecordId == formRecordId && g.ContentChangeOperationId == contentChangeOperationId).ToListAsync(cancellationToken).ConfigureAwait(false));
            rows.AddRange(await context.FileAttachmentVersions.AsNoTracking().Where(v => v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId).ToListAsync(cancellationToken).ConfigureAwait(false));
            return rows.OrderBy(r => r.ItemKindCode).ThenBy(r => r.ItemId).ToList();
        }

        public async Task<Dictionary<(Guid FormRecordId, Guid ContentChangeOperationId), (FormRecordRevision? Header, List<ISignedContentRow> Rows)>> GetStagedContentBatchAsync(IReadOnlyCollection<(Guid FormRecordId, Guid ContentChangeOperationId)> pairs, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(pairs);
            var wanted = pairs.ToHashSet();
            var records = wanted.Select(p => p.FormRecordId).Distinct().ToList();
            var operations = wanted.Select(p => p.ContentChangeOperationId).Distinct().ToList();
            var result = wanted.ToDictionary(p => p, _ => ((FormRecordRevision?)null, new List<ISignedContentRow>()));
            if (wanted.Count == 0)
            {
                return result;
            }

            // One query per table over the record and operation sets, then exact pair filtering in memory (operation ids are
            // derived per record, so the over-fetch is empty in practice; the filter makes it correct regardless).
            foreach (var header in await context.FormRecordRevisions.AsNoTracking().Where(r => records.Contains(r.FormRecordId) && operations.Contains(r.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                if (result.TryGetValue((header.FormRecordId, header.ContentChangeOperationId), out var slot))
                {
                    result[(header.FormRecordId, header.ContentChangeOperationId)] = (header, slot.Item2);
                }
            }

            void Add(IEnumerable<ISignedContentRow> rows)
            {
                foreach (var row in rows)
                {
                    if (result.TryGetValue((row.FormRecordId, row.ContentChangeOperationId), out var slot))
                    {
                        slot.Item2.Add(row);
                    }
                }
            }

            Add(await context.FieldStringValues.AsNoTracking().Where(v => records.Contains(v.FormRecordId) && operations.Contains(v.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            Add(await context.FieldIntegerValues.AsNoTracking().Where(v => records.Contains(v.FormRecordId) && operations.Contains(v.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            Add(await context.FieldDecimalValues.AsNoTracking().Where(v => records.Contains(v.FormRecordId) && operations.Contains(v.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            Add(await context.FieldDateValues.AsNoTracking().Where(v => records.Contains(v.FormRecordId) && operations.Contains(v.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            Add(await context.FieldDateTimeValues.AsNoTracking().Where(v => records.Contains(v.FormRecordId) && operations.Contains(v.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            Add(await context.FieldGuidValues.AsNoTracking().Where(v => records.Contains(v.FormRecordId) && operations.Contains(v.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            Add(await context.FieldEncryptedValues.AsNoTracking().Where(v => records.Contains(v.FormRecordId) && operations.Contains(v.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            Add(await context.FieldBooleanValues.AsNoTracking().Where(v => records.Contains(v.FormRecordId) && operations.Contains(v.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            Add(await context.FieldOptionValues.AsNoTracking().Where(v => records.Contains(v.FormRecordId) && operations.Contains(v.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            Add(await context.FormRecordGroupRevisions.AsNoTracking().Where(g => records.Contains(g.FormRecordId) && operations.Contains(g.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            Add(await context.FileAttachmentVersions.AsNoTracking().Where(v => records.Contains(v.FormRecordId) && operations.Contains(v.ContentChangeOperationId)).ToListAsync(cancellationToken).ConfigureAwait(false));
            foreach (var key in result.Keys.ToList())
            {
                var (header, rows) = result[key];
                result[key] = (header, rows.OrderBy(r => r.ItemKindCode).ThenBy(r => r.ItemId).ToList()); // the per-record order
            }

            return result;
        }

        public Task<UploadSession?> FindUploadSessionAsync(Guid tenantId, Guid uploadSessionId, CancellationToken cancellationToken) =>
            context.UploadSessions.FirstOrDefaultAsync(s => s.TenantId == tenantId && s.UploadSessionId == uploadSessionId, cancellationToken);

        public Task<UploadSession?> FindUploadSessionByIdempotencyAsync(Guid tenantId, Guid ownerUserId, string idempotencyKey, CancellationToken cancellationToken) =>
            context.UploadSessions.FirstOrDefaultAsync(s => s.TenantId == tenantId && s.OwnerUserId == ownerUserId && s.SessionIdempotencyKey == idempotencyKey, cancellationToken);

        public Task<List<UploadSession>> GetUploadSessionsForUserAsync(Guid tenantId, Guid ownerUserId, IReadOnlyCollection<string> states, CancellationToken cancellationToken) =>
            context.UploadSessions.AsNoTracking().Where(s => s.TenantId == tenantId && s.OwnerUserId == ownerUserId && states.Contains(s.SessionState)).OrderByDescending(s => s.SessionCreatedOn).Take(100).ToListAsync(cancellationToken);

        public async Task<StorePage<UploadSession>> QueryUploadSessionsForUserAsync(Guid tenantId, Guid ownerUserId, UploadSessionFilter filter, int offset, int limit, CancellationToken cancellationToken)
        {
            var states = filter.States.ToList();
            var query = context.UploadSessions.AsNoTracking().Where(s => s.TenantId == tenantId && s.OwnerUserId == ownerUserId && states.Contains(s.SessionState));
            if (!string.IsNullOrEmpty(filter.FileNameContains))
            {
                var pattern = "%" + LikeEscape(filter.FileNameContains) + "%";
                query = query.Where(s => EF.Functions.ILike(s.OriginalFileName, pattern, "\\"));
            }

            if (filter.CreatedFrom is { } from)
            {
                query = query.Where(s => s.SessionCreatedOn >= from);
            }

            if (filter.CreatedBefore is { } before)
            {
                query = query.Where(s => s.SessionCreatedOn < before);
            }

            var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
            var items = await query.OrderByDescending(s => s.SessionCreatedOn).ThenByDescending(s => s.UploadSessionId).Skip(offset).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
            return new StorePage<UploadSession>(items, total);
        }

        public Task<List<UploadSessionStatistic>> GetUploadSessionStatisticsAsync(Guid tenantId, Guid ownerUserId, DateTimeOffset createdFrom, CancellationToken cancellationToken) =>
            context.UploadSessions.AsNoTracking().Where(s => s.TenantId == tenantId && s.OwnerUserId == ownerUserId && s.SessionCreatedOn >= createdFrom)
                .Select(s => new UploadSessionStatistic(s.SessionState, s.SessionCreatedOn)).ToListAsync(cancellationToken);

        public Task<List<UploadSession>> GetSessionsDueForStagingPurgeAsync(DateTimeOffset now, DateTimeOffset terminalBefore, int limit, CancellationToken cancellationToken) =>
            context.UploadSessions
                .Where(s => s.StagingObjectPurgedOn == null
                            && (((s.SessionState == UploadSessionStates.Open || s.SessionState == UploadSessionStates.Completed) && s.SessionExpiresOn < now)
                                || ((s.SessionState == UploadSessionStates.Processed || s.SessionState == UploadSessionStates.Committed || s.SessionState == UploadSessionStates.Rejected
                                     || s.SessionState == UploadSessionStates.Cancelled || s.SessionState == UploadSessionStates.Failed || s.SessionState == UploadSessionStates.Expired)
                                    && s.SessionModifiedOn < terminalBefore)))
                .OrderBy(s => s.SessionModifiedOn)
                .Take(limit)
                .ToListAsync(cancellationToken);

        public void AddUploadSession(UploadSession session) => context.UploadSessions.Add(session);

        public void AddProcessingJob(DocumentProcessingJob job) => context.DocumentProcessingJobs.Add(job);

        public async Task<DocumentProcessingJob?> LeaseNextProcessingJobAsync(string leaseOwner, TimeSpan leaseDuration, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            var job = await context.DocumentProcessingJobs
                .FromSqlInterpolated($"SELECT * FROM document_processing_jobs WHERE (job_state = 'Queued' OR job_state = 'ScanPending' OR (job_state = 'Leased' AND lease_expires_on < {now})) AND next_attempt_on <= {now} ORDER BY next_attempt_on LIMIT 1 FOR UPDATE SKIP LOCKED")
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (job is null)
            {
                return null;
            }

            job.JobState = ProcessingJobStates.Leased;
            job.LeaseOwnerName = leaseOwner;
            job.LeaseExpiresOn = now.Add(leaseDuration);
            job.AttemptCount++;
            job.JobModifiedOn = now;
            return job;
        }

        public Task<DocumentProcessingJob?> FindProcessingJobAsync(Guid uploadSessionId, CancellationToken cancellationToken) =>
            context.DocumentProcessingJobs.FirstOrDefaultAsync(j => j.UploadSessionId == uploadSessionId, cancellationToken);

        public Task<FileAttachment?> FindAttachmentAsync(Guid tenantId, Guid fileAttachmentId, CancellationToken cancellationToken) =>
            context.FileAttachments.FirstOrDefaultAsync(a => a.TenantId == tenantId && a.FileAttachmentId == fileAttachmentId, cancellationToken);

        public Task<List<FileAttachment>> GetAttachmentsAsync(Guid formRecordId, CancellationToken cancellationToken) =>
            context.FileAttachments.Where(a => a.FormRecordId == formRecordId).OrderBy(a => a.AttachmentCreatedOn).ToListAsync(cancellationToken);

        public void AddAttachment(FileAttachment attachment) => context.FileAttachments.Add(attachment);

        public Task<FileAttachmentVersion?> FindAttachmentVersionAsync(Guid fileAttachmentVersionId, CancellationToken cancellationToken) =>
            context.FileAttachmentVersions.FirstOrDefaultAsync(v => v.FileAttachmentVersionId == fileAttachmentVersionId, cancellationToken);

        public Task<List<FileAttachmentVersion>> GetAttachmentVersionsAsync(Guid fileAttachmentId, CancellationToken cancellationToken) =>
            context.FileAttachmentVersions.AsNoTracking().Where(v => v.FileAttachmentId == fileAttachmentId).OrderByDescending(v => v.VersionNumber).ToListAsync(cancellationToken);

        public void AddAttachmentVersion(FileAttachmentVersion version) => context.FileAttachmentVersions.Add(version);

        public void AddShareProjection(RecordShare share, IEnumerable<RecordShareField> fields)
        {
            context.RecordShares.Add(share);
            context.RecordShareFields.AddRange(fields);
        }

        public Task<RecordShare?> FindShareProjectionAsync(Guid tenantId, Guid recordShareId, CancellationToken cancellationToken) =>
            context.RecordShares.FirstOrDefaultAsync(s => s.TenantId == tenantId && s.RecordShareId == recordShareId, cancellationToken);

        public Task<List<RecordShare>> GetSharesOfRecordAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken) =>
            context.RecordShares.AsNoTracking().Where(s => s.TenantId == tenantId && s.FormRecordId == formRecordId).OrderBy(s => s.ShareCreatedOn).ToListAsync(cancellationToken);

        public Task<List<RecordShareField>> GetShareFieldsOfRecordAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken) =>
            context.RecordShareFields.AsNoTracking().Where(f => f.TenantId == tenantId && context.RecordShares.Any(s => s.RecordShareId == f.RecordShareId && s.FormRecordId == formRecordId)).ToListAsync(cancellationToken);

        public Task<List<RecordShareField>> GetShareFieldsOfShareAsync(Guid tenantId, Guid recordShareId, CancellationToken cancellationToken) =>
            context.RecordShareFields.Where(f => f.TenantId == tenantId && f.RecordShareId == recordShareId).ToListAsync(cancellationToken);

        public void AddShareFields(IEnumerable<RecordShareField> fields) => context.RecordShareFields.AddRange(fields);

        public void RemoveShareFields(IEnumerable<RecordShareField> fields) => context.RecordShareFields.RemoveRange(fields);

        public void AddTeamProjection(Team team) => context.Teams.Add(team);

        public Task<Team?> FindTeamProjectionAsync(Guid tenantId, Guid teamId, CancellationToken cancellationToken) =>
            context.Teams.FirstOrDefaultAsync(t => t.TenantId == tenantId && t.TeamId == teamId, cancellationToken);

        public Task<List<Team>> GetTeamsAsync(Guid tenantId, CancellationToken cancellationToken) =>
            context.Teams.AsNoTracking().Where(t => t.TenantId == tenantId).OrderBy(t => t.TeamName).ToListAsync(cancellationToken);

        public void AddTeamMembershipProjection(TeamMembership membership) => context.TeamMemberships.Add(membership);

        public Task<TeamMembership?> FindActiveTeamMembershipProjectionAsync(Guid tenantId, Guid teamId, Guid userId, CancellationToken cancellationToken) =>
            context.TeamMemberships.FirstOrDefaultAsync(m => m.TenantId == tenantId && m.TeamId == teamId && m.UserId == userId && m.RemovedOn == null, cancellationToken);

        public Task<List<TeamMembership>> GetActiveTeamMembershipsAsync(Guid tenantId, Guid? teamId, CancellationToken cancellationToken) =>
            context.TeamMemberships.AsNoTracking().Where(m => m.TenantId == tenantId && m.RemovedOn == null && (teamId == null || m.TeamId == teamId)).OrderBy(m => m.CreatedOn).ToListAsync(cancellationToken);

        public Task<List<TeamMembership>> GetActiveTeamMembershipsOfUserAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
            context.TeamMemberships.AsNoTracking().Where(m => m.TenantId == tenantId && m.UserId == userId && m.RemovedOn == null).OrderBy(m => m.CreatedOn).ToListAsync(cancellationToken);

        public void AddAuditEvent(AuditEvent auditEvent) => context.AuditEvents.Add(auditEvent);

        public Task<List<AuditEvent>> GetRecordAuditEventsAsync(Guid tenantId, Guid formRecordId, int limit, CancellationToken cancellationToken) =>
            context.AuditEvents.AsNoTracking().Where(e => e.TenantId == tenantId && e.FormRecordId == formRecordId).OrderByDescending(e => e.EventOccurredOn).ThenByDescending(e => e.AuditSequence).Take(limit).ToListAsync(cancellationToken);

        public Task<List<AuditEvent>> GetActorAuditEventsAsync(Guid tenantId, Guid actorUserId, int limit, CancellationToken cancellationToken) =>
            context.AuditEvents.AsNoTracking().Where(e => e.TenantId == tenantId && e.ActorUserId == actorUserId).OrderByDescending(e => e.EventOccurredOn).ThenByDescending(e => e.AuditSequence).Take(limit).ToListAsync(cancellationToken);

        public Task<List<AuditEvent>> QueryOrganizationAuditEventsAsync(Guid tenantId, OrganizationAuditEventFilter filter, AuditEventPosition? after, int limit, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(filter);
            var query = context.AuditEvents.AsNoTracking().Where(e => e.TenantId == tenantId);
            if (filter.OccurredFrom is { } from)
            {
                query = query.Where(e => e.EventOccurredOn >= from);
            }

            if (filter.OccurredBefore is { } before)
            {
                query = query.Where(e => e.EventOccurredOn < before);
            }

            if (filter.ActorUserId is { } actor)
            {
                query = query.Where(e => e.ActorUserId == actor);
            }

            if (filter.EventAction is { } action)
            {
                query = query.Where(e => e.EventAction == action);
            }

            if (filter.EventCategory is { } category)
            {
                query = query.Where(e => e.EventCategory == category);
            }

            if (filter.EventOutcome is { } outcome)
            {
                query = query.Where(e => e.EventOutcome == outcome);
            }

            if (filter.TargetEntityType is { } entityType)
            {
                query = query.Where(e => e.TargetEntityType == entityType);
            }

            if (filter.TargetEntityId is { } entityId)
            {
                query = query.Where(e => e.TargetEntityId == entityId);
            }

            if (filter.FormRecordId is { } recordId)
            {
                query = query.Where(e => e.FormRecordId == recordId);
            }

            if (filter.CorrelationIdentifier is { } correlation)
            {
                query = query.Where(e => e.CorrelationIdentifier == correlation);
            }

            if (filter.ExcludedActions.Count > 0)
            {
                var excluded = filter.ExcludedActions.ToList();
                query = query.Where(e => !excluded.Contains(e.EventAction));
            }

            if (after is { } position)
            {
                query = query.Where(e => e.EventOccurredOn < position.OccurredOn || (e.EventOccurredOn == position.OccurredOn && e.AuditSequence < position.Sequence));
            }

            return query.OrderByDescending(e => e.EventOccurredOn).ThenByDescending(e => e.AuditSequence).Take(limit).ToListAsync(cancellationToken);
        }

        public Task<AuditEvent?> FindOrganizationAuditEventAsync(Guid tenantId, Guid auditEventId, CancellationToken cancellationToken) =>
            context.AuditEvents.AsNoTracking().FirstOrDefaultAsync(e => e.TenantId == tenantId && e.AuditEventId == auditEventId, cancellationToken);

        public async Task<StorePage<AuditEvent>> QueryActorAuditEventsAsync(Guid tenantId, Guid actorUserId, ActorAuditEventFilter filter, int offset, int limit, CancellationToken cancellationToken)
        {
            var query = context.AuditEvents.AsNoTracking().Where(e => e.TenantId == tenantId && e.ActorUserId == actorUserId);
            if (!string.IsNullOrEmpty(filter.EventCategory))
            {
                query = query.Where(e => e.EventCategory == filter.EventCategory);
            }

            if (!string.IsNullOrEmpty(filter.EventOutcome))
            {
                query = query.Where(e => e.EventOutcome == filter.EventOutcome);
            }

            if (filter.OccurredFrom is { } from)
            {
                query = query.Where(e => e.EventOccurredOn >= from);
            }

            if (filter.OccurredBefore is { } before)
            {
                query = query.Where(e => e.EventOccurredOn < before);
            }

            var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
            var items = await query.OrderByDescending(e => e.EventOccurredOn).ThenByDescending(e => e.AuditSequence).Skip(offset).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
            return new StorePage<AuditEvent>(items, total);
        }

        public Task<List<string>> GetActorAuditCategoriesAsync(Guid tenantId, Guid actorUserId, CancellationToken cancellationToken) =>
            context.AuditEvents.AsNoTracking().Where(e => e.TenantId == tenantId && e.ActorUserId == actorUserId).Select(e => e.EventCategory).Distinct().OrderBy(c => c).ToListAsync(cancellationToken);

        public Task<List<AuditEvent>> GetTargetAuditEventsAsync(Guid tenantId, string targetEntityType, Guid targetEntityId, int limit, CancellationToken cancellationToken) =>
            context.AuditEvents.AsNoTracking().Where(e => e.TenantId == tenantId && e.TargetEntityType == targetEntityType && e.TargetEntityId == targetEntityId)
                .OrderBy(e => e.EventOccurredOn).ThenBy(e => e.AuditSequence).Take(limit).ToListAsync(cancellationToken);

        public Task<OrganizationBranding?> FindBrandingAsync(Guid tenantId, CancellationToken cancellationToken) =>
            context.OrganizationBrandings.FirstOrDefaultAsync(b => b.TenantId == tenantId, cancellationToken);

        public void AddBranding(OrganizationBranding branding) => context.OrganizationBrandings.Add(branding);

        public Task<OrganizationSecurityPolicy?> FindSecurityPolicyAsync(Guid tenantId, CancellationToken cancellationToken) =>
            context.OrganizationSecurityPolicies.FirstOrDefaultAsync(p => p.TenantId == tenantId, cancellationToken);

        public void AddSecurityPolicy(OrganizationSecurityPolicy policy) => context.OrganizationSecurityPolicies.Add(policy);

        /// <summary>
        /// Phase C6 M0 (S3). Records whose projected accepted operation holds rows of the field in the old form. The projected
        /// operation is used only when corroborated (<see cref="AcceptedHeadProjection.Resolve"/>); a record whose accepted
        /// operation cannot be resolved locally is reported as unresolved — never estimated from the highest staged revision,
        /// which can be an abandoned candidate. Nothing here is an authorization, integrity or completeness decision.
        /// </summary>
        public async Task<LegacyRecordEstimate> EstimateOldFormRecordsAsync(Guid fieldDefinitionId, bool encryptedForm, CancellationToken cancellationToken)
        {
            var rows = encryptedForm
                ? await context.FieldEncryptedValues.Where(v => v.FieldDefinitionId == fieldDefinitionId).Select(v => new { v.FormRecordId, v.ContentChangeOperationId }).ToListAsync(cancellationToken).ConfigureAwait(false)
                : await context.FieldStringValues.Where(v => v.FieldDefinitionId == fieldDefinitionId).Select(v => new { v.FormRecordId, v.ContentChangeOperationId })
                    .Concat(context.FieldIntegerValues.Where(v => v.FieldDefinitionId == fieldDefinitionId).Select(v => new { v.FormRecordId, v.ContentChangeOperationId }))
                    .Concat(context.FieldDecimalValues.Where(v => v.FieldDefinitionId == fieldDefinitionId).Select(v => new { v.FormRecordId, v.ContentChangeOperationId }))
                    .Concat(context.FieldDateValues.Where(v => v.FieldDefinitionId == fieldDefinitionId).Select(v => new { v.FormRecordId, v.ContentChangeOperationId }))
                    .Concat(context.FieldDateTimeValues.Where(v => v.FieldDefinitionId == fieldDefinitionId).Select(v => new { v.FormRecordId, v.ContentChangeOperationId }))
                    .Concat(context.FieldGuidValues.Where(v => v.FieldDefinitionId == fieldDefinitionId).Select(v => new { v.FormRecordId, v.ContentChangeOperationId }))
                    .Concat(context.FieldBooleanValues.Where(v => v.FieldDefinitionId == fieldDefinitionId).Select(v => new { v.FormRecordId, v.ContentChangeOperationId }))
                    .Concat(context.FieldOptionValues.Where(v => v.FieldDefinitionId == fieldDefinitionId).Select(v => new { v.FormRecordId, v.ContentChangeOperationId }))
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (rows.Count == 0)
            {
                return new LegacyRecordEstimate([], []);
            }

            var resolved = await ResolveAcceptedOperationsAsync(rows.Select(r => r.FormRecordId).Distinct().ToList(), cancellationToken).ConfigureAwait(false);
            var holders = rows.Where(r => resolved.TryGetValue(r.FormRecordId, out var op) && op is { } accepted && accepted == r.ContentChangeOperationId)
                .GroupBy(r => r.FormRecordId)
                .Select(g => new LegacyPlaintextRecord(g.Key, g.Count()))
                .OrderBy(r => r.FormRecordId)
                .ToList();
            var unresolved = rows.Select(r => r.FormRecordId).Distinct().Where(id => !resolved.ContainsKey(id)).OrderBy(id => id).ToList();
            return new LegacyRecordEstimate(holders, unresolved);
        }

        /// <summary>The corroborated projected accepted operation of each record (null value: the Authority reported no accepted content); records that cannot be resolved are absent (see <see cref="AcceptedHeadProjection.Resolve"/>).</summary>
        private async Task<Dictionary<Guid, Guid?>> ResolveAcceptedOperationsAsync(List<Guid> recordIds, CancellationToken cancellationToken)
        {
            var projected = (await context.FormRecords.Where(r => recordIds.Contains(r.FormRecordId)).Select(r => new { r.FormRecordId, r.AcceptedContentChangeOperationId, r.RecordRevision }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToDictionary(r => r.FormRecordId);
            var headers = (await context.FormRecordRevisions.Where(r => recordIds.Contains(r.FormRecordId)).Select(r => new { r.FormRecordId, r.ContentChangeOperationId, r.ContentRevision }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToLookup(r => r.FormRecordId, r => new AcceptedHeadProjection.StagedHeader(r.ContentChangeOperationId, r.ContentRevision));
            var result = new Dictionary<Guid, Guid?>();
            foreach (var recordId in recordIds)
            {
                if (!projected.TryGetValue(recordId, out var record))
                {
                    continue; // no projection row at all: unresolved
                }

                var resolution = AcceptedHeadProjection.Resolve(record.AcceptedContentChangeOperationId, record.RecordRevision, headers[recordId]);
                if (resolution.Kind != AcceptedHeadProjection.ResolutionKind.Unresolved)
                {
                    result[recordId] = resolution.OperationId;
                }
            }

            return result;
        }

        public async Task<List<Guid>> GetFormRecordIdsOfFormAsync(Guid formDefinitionId, CancellationToken cancellationToken) =>
            await context.FormRecords.AsNoTracking().Where(r => r.FormDefinitionId == formDefinitionId).Select(r => r.FormRecordId).ToListAsync(cancellationToken).ConfigureAwait(false);

        public async Task<int> CountPlaintextRowsInOperationAsync(Guid fieldDefinitionId, Guid formRecordId, Guid contentChangeOperationId, CancellationToken cancellationToken)
        {
            var count = 0;
            count += await context.FieldStringValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId && v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldIntegerValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId && v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldDecimalValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId && v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldDateValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId && v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldDateTimeValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId && v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldGuidValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId && v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldBooleanValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId && v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldOptionValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId && v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId, cancellationToken).ConfigureAwait(false);
            return count;
        }

        public Task<int> CountEncryptedRowsInOperationAsync(Guid fieldDefinitionId, Guid formRecordId, Guid contentChangeOperationId, CancellationToken cancellationToken) =>
            context.FieldEncryptedValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId && v.FormRecordId == formRecordId && v.ContentChangeOperationId == contentChangeOperationId, cancellationToken);

        public void AddProtectionMigration(FieldProtectionMigration migration) => context.FieldProtectionMigrations.Add(migration);

        public void AddProtectionMigrationItem(FieldProtectionMigrationItem item) => context.FieldProtectionMigrationItems.Add(item);

        public Task<FieldProtectionMigration?> FindProtectionMigrationAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken) =>
            context.FieldProtectionMigrations.FirstOrDefaultAsync(m => m.FieldProtectionMigrationId == fieldProtectionMigrationId, cancellationToken);

        public Task<FieldProtectionMigration?> FindLatestProtectionMigrationAsync(Guid fieldDefinitionId, CancellationToken cancellationToken) =>
            context.FieldProtectionMigrations.Where(m => m.FieldDefinitionId == fieldDefinitionId).OrderByDescending(m => m.ProtectionPolicyRevision).FirstOrDefaultAsync(cancellationToken);

        public async Task<FieldProtectionMigration?> LeaseNextProtectionMigrationAsync(string leaseOwner, TimeSpan leaseDuration, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            var migration = await context.FieldProtectionMigrations
                .FromSqlInterpolated($"SELECT * FROM field_protection_migrations WHERE migration_state IN ('Queued','Running','Blocked') AND next_attempt_on <= {now} AND (lease_expires_on IS NULL OR lease_expires_on < {now}) ORDER BY next_attempt_on LIMIT 1 FOR UPDATE SKIP LOCKED")
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (migration is null)
            {
                return null;
            }

            migration.LeaseOwnerName = leaseOwner;
            migration.LeaseExpiresOn = now.Add(leaseDuration);
            migration.MigrationModifiedOn = now;
            return migration;
        }

        public Task<List<FieldProtectionMigrationItem>> GetPendingProtectionMigrationItemsAsync(Guid fieldProtectionMigrationId, int limit, CancellationToken cancellationToken) =>
            context.FieldProtectionMigrationItems.AsNoTracking().Where(i => i.FieldProtectionMigrationId == fieldProtectionMigrationId && i.ItemState == FieldProtectionMigrationItemStates.Pending).OrderBy(i => i.LastAttemptOn ?? DateTimeOffset.MinValue).ThenBy(i => i.FormRecordId).Take(limit).ToListAsync(cancellationToken);

        public Task<FieldProtectionMigrationItem?> FindProtectionMigrationItemAsync(Guid fieldProtectionMigrationItemId, CancellationToken cancellationToken) =>
            context.FieldProtectionMigrationItems.FirstOrDefaultAsync(i => i.FieldProtectionMigrationItemId == fieldProtectionMigrationItemId, cancellationToken);

        public async Task<HashSet<Guid>> GetProtectionMigrationItemRecordIdsAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken) =>
            (await context.FieldProtectionMigrationItems.AsNoTracking().Where(i => i.FieldProtectionMigrationId == fieldProtectionMigrationId).Select(i => i.FormRecordId).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();

        public Task<List<FieldProtectionMigrationItem>> GetProtectionMigrationItemsAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken) =>
            context.FieldProtectionMigrationItems.Where(i => i.FieldProtectionMigrationId == fieldProtectionMigrationId).ToListAsync(cancellationToken);

        public Task<List<ProtectionMigrationAttempt>> GetProtectionMigrationAttemptsForRecordAsync(Guid formDefinitionId, Guid formRecordId, CancellationToken cancellationToken) =>
            context.FieldProtectionMigrationItems.AsNoTracking()
                .Where(i => i.FormRecordId == formRecordId && context.FieldProtectionMigrations.Any(m => m.FieldProtectionMigrationId == i.FieldProtectionMigrationId && m.FormDefinitionId == formDefinitionId))
                .Select(i => new ProtectionMigrationAttempt(i.FieldProtectionMigrationId, i.AttemptCount))
                .ToListAsync(cancellationToken);

        public Task<List<FieldProtectionMigrationItem>> GetFailedProtectionMigrationItemsAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken) =>
            context.FieldProtectionMigrationItems.Where(i => i.FieldProtectionMigrationId == fieldProtectionMigrationId && i.ItemState == FieldProtectionMigrationItemStates.Failed).ToListAsync(cancellationToken);

        public Task<int> CountPendingProtectionMigrationItemsAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken) =>
            context.FieldProtectionMigrationItems.CountAsync(i => i.FieldProtectionMigrationId == fieldProtectionMigrationId && i.ItemState == FieldProtectionMigrationItemStates.Pending, cancellationToken);

        public Task<FieldProtectionMigrationItem?> FindProtectionMigrationItemForRecordAsync(Guid fieldProtectionMigrationId, Guid formRecordId, CancellationToken cancellationToken) =>
            context.FieldProtectionMigrationItems.FirstOrDefaultAsync(i => i.FieldProtectionMigrationId == fieldProtectionMigrationId && i.FormRecordId == formRecordId, cancellationToken);

        public async Task<HashSet<Guid>> GetExistingFormRecordIdsAsync(IReadOnlyCollection<Guid> formRecordIds, CancellationToken cancellationToken) =>
            formRecordIds.Count == 0 ? [] : (await context.FormRecords.AsNoTracking().Where(r => formRecordIds.Contains(r.FormRecordId)).Select(r => r.FormRecordId).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();

        public async Task<int> CountOldFormRowsOfFieldAsync(Guid fieldDefinitionId, bool encryptedForm, CancellationToken cancellationToken)
        {
            if (encryptedForm)
            {
                return await context.FieldEncryptedValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId, cancellationToken).ConfigureAwait(false);
            }

            var count = 0;
            count += await context.FieldStringValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldIntegerValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldDecimalValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldDateValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldDateTimeValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldGuidValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldBooleanValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId, cancellationToken).ConfigureAwait(false);
            count += await context.FieldOptionValues.CountAsync(v => v.FieldDefinitionId == fieldDefinitionId, cancellationToken).ConfigureAwait(false);
            return count;
        }

        public void AddProtectionReconciliation(FieldProtectionReconciliation reconciliation) => context.FieldProtectionReconciliations.Add(reconciliation);

        public Task<FieldProtectionReconciliation?> FindProtectionReconciliationAsync(Guid fieldProtectionReconciliationId, CancellationToken cancellationToken) =>
            context.FieldProtectionReconciliations.FirstOrDefaultAsync(r => r.FieldProtectionReconciliationId == fieldProtectionReconciliationId, cancellationToken);

        public Task<FieldProtectionReconciliation?> FindLatestProtectionReconciliationAsync(Guid fieldDefinitionId, CancellationToken cancellationToken) =>
            context.FieldProtectionReconciliations.Where(r => r.FieldDefinitionId == fieldDefinitionId).OrderByDescending(r => r.ReconciliationRequestedOn).ThenByDescending(r => r.FieldProtectionReconciliationId).FirstOrDefaultAsync(cancellationToken);

        public Task<FieldProtectionReconciliation?> FindActiveProtectionReconciliationAsync(Guid fieldDefinitionId, CancellationToken cancellationToken) =>
            context.FieldProtectionReconciliations.FirstOrDefaultAsync(r => r.FieldDefinitionId == fieldDefinitionId && (r.ReconciliationState == FieldProtectionReconciliationStates.Queued || r.ReconciliationState == FieldProtectionReconciliationStates.Running || r.ReconciliationState == FieldProtectionReconciliationStates.Blocked), cancellationToken);

        public Task<int> CountProtectionReconciliationsOfMigrationAsync(Guid fieldProtectionMigrationId, CancellationToken cancellationToken) =>
            context.FieldProtectionReconciliations.CountAsync(r => r.FieldProtectionMigrationId == fieldProtectionMigrationId, cancellationToken);

        public async Task<FieldProtectionReconciliation?> LeaseNextProtectionReconciliationAsync(string leaseOwner, TimeSpan leaseDuration, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            var reconciliation = await context.FieldProtectionReconciliations
                .FromSqlInterpolated($"SELECT * FROM field_protection_reconciliations WHERE reconciliation_state IN ('Queued','Running','Blocked') AND next_attempt_on <= {now} AND (lease_expires_on IS NULL OR lease_expires_on < {now}) ORDER BY next_attempt_on LIMIT 1 FOR UPDATE SKIP LOCKED")
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (reconciliation is null)
            {
                return null;
            }

            reconciliation.LeaseOwnerName = leaseOwner;
            reconciliation.LeaseExpiresOn = now.Add(leaseDuration);
            reconciliation.ReconciliationModifiedOn = now;
            return reconciliation;
        }

        public void AddAuthorityCommandOperation(AuthorityCommandOperation operation) => context.AuthorityCommandOperations.Add(operation);

        public async Task<bool> TryAddAuthorityCommandOperationAsync(AuthorityCommandOperation operation, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(operation);
            // Parameterized; ON CONFLICT keeps the first request's row when two requests with the same key race (RC-12).
            var inserted = await context.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO authority_command_operations
                (authority_command_operation_id, tenant_id, initiated_by_user_id, command_kind_name, team_id, member_user_id, authority_idempotency_key,
                 request_correlation_identifier, operation_created_on, operation_state_name, next_attempt_on, attempt_count, consecutive_error_count, operation_modified_on)
                VALUES ({operation.AuthorityCommandOperationId}, {operation.TenantId}, {operation.InitiatedByUserId}, {operation.CommandKindName}, {operation.TeamId}, {operation.MemberUserId}, {operation.AuthorityIdempotencyKey},
                 {operation.RequestCorrelationIdentifier}, {operation.OperationCreatedOn}, {operation.OperationStateName}, {operation.NextAttemptOn}, 0, 0, {operation.OperationModifiedOn})
                ON CONFLICT (tenant_id, authority_idempotency_key) DO NOTHING", cancellationToken).ConfigureAwait(false);
            return inserted == 1;
        }

        public Task<AuthorityCommandOperation?> FindAuthorityCommandOperationByKeyAsync(Guid tenantId, string authorityIdempotencyKey, CancellationToken cancellationToken) =>
            context.AuthorityCommandOperations.FirstOrDefaultAsync(o => o.TenantId == tenantId && o.AuthorityIdempotencyKey == authorityIdempotencyKey, cancellationToken);

        public Task<AuthorityCommandOperation?> FindAuthorityCommandOperationAsync(Guid authorityCommandOperationId, bool lockForUpdate, CancellationToken cancellationToken) =>
            lockForUpdate
                ? context.AuthorityCommandOperations.FromSqlInterpolated($"SELECT * FROM authority_command_operations WHERE authority_command_operation_id = {authorityCommandOperationId} FOR UPDATE").AsTracking().FirstOrDefaultAsync(cancellationToken)
                : context.AuthorityCommandOperations.FirstOrDefaultAsync(o => o.AuthorityCommandOperationId == authorityCommandOperationId, cancellationToken);

        public async Task<AuthorityCommandOperation?> LeaseNextAuthorityCommandOperationAsync(string leaseOwner, TimeSpan leaseDuration, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            var operation = await context.AuthorityCommandOperations
                .FromSqlInterpolated($"SELECT * FROM authority_command_operations WHERE ((operation_state_name IN ('AwaitingCommit','AwaitingEffective','AwaitingQuarantineClearance')) OR (operation_state_name = 'NotCommitted' AND late_commit_detected_on IS NULL AND late_commit_sweep_until > {now})) AND next_attempt_on <= {now} AND (lease_expires_on IS NULL OR lease_expires_on < {now}) ORDER BY next_attempt_on LIMIT 1 FOR UPDATE SKIP LOCKED")
                .AsTracking().FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (operation is null)
            {
                return null;
            }

            operation.LeaseOwnerName = leaseOwner;
            operation.LeaseExpiresOn = now.Add(leaseDuration);
            operation.OperationModifiedOn = now;
            return operation;
        }

        public Task<List<AuthorityCommandOperation>> GetOpenAuthorityCommandOperationsAsync(Guid tenantId, Guid teamId, CancellationToken cancellationToken) =>
            context.AuthorityCommandOperations.AsNoTracking()
                .Where(o => o.TenantId == tenantId && o.TeamId == teamId
                            && (o.OperationStateName == AuthorityCommandOperationStates.AwaitingCommit || o.OperationStateName == AuthorityCommandOperationStates.AwaitingEffective
                                || o.OperationStateName == AuthorityCommandOperationStates.AwaitingQuarantineClearance || o.OperationStateName == AuthorityCommandOperationStates.ReconciliationError
                                || ((o.OperationStateName == AuthorityCommandOperationStates.AuthorityFailed || o.OperationStateName == AuthorityCommandOperationStates.NotCommitted) && o.OperationReviewedOn == null)))
                .OrderBy(o => o.OperationCreatedOn).Take(100).ToListAsync(cancellationToken);

        public async Task<TeamMembershipProjectionState> LockTeamMembershipProjectionStateAsync(Guid tenantId, Guid teamId, Guid memberUserId, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO team_membership_projection_states (team_membership_projection_state_id, tenant_id, team_id, member_user_id, projected_membership_present, projected_membership_revision, projection_state_modified_on) VALUES ({Guid.CreateVersion7()}, {tenantId}, {teamId}, {memberUserId}, false, 0, {now}) ON CONFLICT (tenant_id, team_id, member_user_id) DO NOTHING",
                cancellationToken).ConfigureAwait(false);
            return await context.TeamMembershipProjectionStates
                .FromSqlInterpolated($"SELECT * FROM team_membership_projection_states WHERE tenant_id = {tenantId} AND team_id = {teamId} AND member_user_id = {memberUserId} FOR UPDATE")
                .AsTracking().FirstAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task LockFormPublicationAsync(Guid formDefinitionId, CancellationToken cancellationToken)
        {
            var lockKey = "form-publication|" + formDefinitionId.ToString("D");
            await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken).ConfigureAwait(false);
        }

        public async Task<SecurityIncident?> LockLatestSecurityIncidentAsync(Guid tenantId, string deduplicationKey, CancellationToken cancellationToken)
        {
            // Transaction-scoped advisory lock on (tenant, key): concurrent detections of the same problem serialize here even
            // when no row exists yet, so a burst of failing reads yields one incident. Released at commit or rollback.
            var lockKey = tenantId.ToString("D") + "|" + deduplicationKey;
            await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken).ConfigureAwait(false);
            return await context.SecurityIncidents
                .FromSqlInterpolated($"SELECT * FROM security_incidents WHERE tenant_id = {tenantId} AND incident_deduplication_key = {deduplicationKey} ORDER BY first_detected_on DESC, security_incident_id DESC LIMIT 1 FOR UPDATE")
                .AsTracking().FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }

        public Task<SecurityIncident?> FindSecurityIncidentAsync(Guid tenantId, Guid securityIncidentId, bool lockForUpdate, CancellationToken cancellationToken) =>
            lockForUpdate
                ? context.SecurityIncidents.FromSqlInterpolated($"SELECT * FROM security_incidents WHERE tenant_id = {tenantId} AND security_incident_id = {securityIncidentId} FOR UPDATE").AsTracking().FirstOrDefaultAsync(cancellationToken)
                : context.SecurityIncidents.AsNoTracking().FirstOrDefaultAsync(i => i.TenantId == tenantId && i.SecurityIncidentId == securityIncidentId, cancellationToken);

        public void AddSecurityIncident(SecurityIncident incident) => context.SecurityIncidents.Add(incident);

        public void AddSecurityIncidentOccurrence(SecurityIncidentOccurrence occurrence) => context.SecurityIncidentOccurrences.Add(occurrence);

        public void AddSecurityIncidentNote(SecurityIncidentNote note) => context.SecurityIncidentNotes.Add(note);

        public async Task<DateTimeOffset?> GetLatestSecurityIncidentOccurrenceOnAsync(Guid securityIncidentId, CancellationToken cancellationToken) =>
            await context.SecurityIncidentOccurrences.AsNoTracking().Where(o => o.SecurityIncidentId == securityIncidentId)
                .OrderByDescending(o => o.OccurrenceDetectedOn).Select(o => (DateTimeOffset?)o.OccurrenceDetectedOn).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        public async Task<StorePage<SecurityIncident>> QuerySecurityIncidentsAsync(Guid tenantId, SecurityIncidentFilter filter, int offset, int limit, CancellationToken cancellationToken)
        {
            var query = context.SecurityIncidents.AsNoTracking().Where(i => i.TenantId == tenantId);
            if (!string.IsNullOrEmpty(filter.IncidentTypeName))
            {
                query = query.Where(i => i.IncidentTypeName == filter.IncidentTypeName);
            }

            if (!string.IsNullOrEmpty(filter.IncidentSeverityName))
            {
                query = query.Where(i => i.IncidentSeverityName == filter.IncidentSeverityName);
            }

            if (!string.IsNullOrEmpty(filter.IncidentStatusName))
            {
                query = query.Where(i => i.IncidentStatusName == filter.IncidentStatusName);
            }

            if (filter.DetectedFrom is { } from)
            {
                query = query.Where(i => i.LastDetectedOn >= from);
            }

            if (filter.DetectedBefore is { } before)
            {
                query = query.Where(i => i.FirstDetectedOn < before);
            }

            if (!string.IsNullOrEmpty(filter.IncidentIdSuffix))
            {
                var suffix = "%" + filter.IncidentIdSuffix;
                query = query.Where(i => EF.Functions.Like(i.SecurityIncidentId.ToString(), suffix));
            }

            if (filter.AssignedToUserId is { } assignee)
            {
                query = query.Where(i => i.AssignedToUserId == assignee);
            }

            if (filter.FormRecordIds is { } recordIds)
            {
                var ids = recordIds.ToList();
                query = query.Where(i => i.FormRecordId != null && ids.Contains(i.FormRecordId.Value));
            }

            var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
            var items = await query.OrderByDescending(i => i.LastDetectedOn).ThenByDescending(i => i.SecurityIncidentId).Skip(offset).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
            return new StorePage<SecurityIncident>(items, total);
        }

        public Task<List<SecurityIncident>> FindSecurityIncidentsByRecordSuffixAsync(Guid tenantId, string recordIdSuffix, int limit, CancellationToken cancellationToken)
        {
            var suffix = "%" + recordIdSuffix;
            return context.SecurityIncidents.AsNoTracking().Where(i => i.TenantId == tenantId && i.FormRecordId != null && EF.Functions.Like(i.FormRecordId.Value.ToString(), suffix))
                .OrderByDescending(i => i.LastDetectedOn).ThenByDescending(i => i.SecurityIncidentId).Take(limit).ToListAsync(cancellationToken);
        }

        public Task<List<SecurityIncidentStatistic>> GetSecurityIncidentStatisticsAsync(Guid tenantId, CancellationToken cancellationToken) =>
            context.SecurityIncidents.AsNoTracking().Where(i => i.TenantId == tenantId)
                .Select(i => new SecurityIncidentStatistic(i.IncidentStatusName, i.IncidentSeverityName, i.IncidentTypeName, i.FirstDetectedOn, i.LastDetectedOn)).ToListAsync(cancellationToken);

        public Task<List<SecurityIncidentOccurrence>> GetSecurityIncidentOccurrencesAsync(Guid securityIncidentId, int limit, CancellationToken cancellationToken) =>
            context.SecurityIncidentOccurrences.AsNoTracking().Where(o => o.SecurityIncidentId == securityIncidentId)
                .OrderByDescending(o => o.OccurrenceDetectedOn).ThenByDescending(o => o.SecurityIncidentOccurrenceId).Take(limit).ToListAsync(cancellationToken);

        public Task<List<SecurityIncidentNote>> GetSecurityIncidentNotesAsync(Guid securityIncidentId, CancellationToken cancellationToken) =>
            context.SecurityIncidentNotes.AsNoTracking().Where(n => n.SecurityIncidentId == securityIncidentId)
                .OrderBy(n => n.NoteCreatedOn).ThenBy(n => n.SecurityIncidentNoteId).ToListAsync(cancellationToken);

        public async Task<List<(Guid CorrelationIdentifier, Guid SecurityIncidentId)>> FindSecurityIncidentsByCorrelationAsync(Guid tenantId, IReadOnlyCollection<Guid> correlationIdentifiers, CancellationToken cancellationToken)
        {
            if (correlationIdentifiers.Count == 0)
            {
                return [];
            }

            var ids = correlationIdentifiers.ToList();
            var rows = await context.SecurityIncidentOccurrences.AsNoTracking().Where(o => o.TenantId == tenantId && ids.Contains(o.RequestCorrelationIdentifier))
                .Select(o => new { o.RequestCorrelationIdentifier, o.SecurityIncidentId }).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
            return [.. rows.Select(r => (r.RequestCorrelationIdentifier, r.SecurityIncidentId))];
        }

        /// <summary>Phase C16 (PG-059): per-state aggregates of one queue, computed in SQL; no job payload, file or record id is read.</summary>
        public async Task<List<JobQueueTally>> GetJobQueueTalliesAsync(Guid tenantId, string queueName, CancellationToken cancellationToken)
        {
            switch (queueName)
            {
                case JobQueueNames.Documents:
                    var documents = await context.DocumentProcessingJobs.AsNoTracking().Where(j => j.TenantId == tenantId).GroupBy(j => j.JobState)
                        .Select(g => new { State = g.Key, Count = g.Count(), Oldest = g.Min(j => j.JobCreatedOn), Retried = g.Count(j => j.AttemptCount > 1) })
                        .ToListAsync(cancellationToken).ConfigureAwait(false);
                    return [.. documents.Select(r => new JobQueueTally(r.State, r.Count, r.Oldest, r.Retried))];
                case JobQueueNames.Exports:
                    var exports = await context.ExportJobs.AsNoTracking().Where(j => j.TenantId == tenantId).GroupBy(j => j.ExportJobState)
                        .Select(g => new { State = g.Key, Count = g.Count(), Oldest = g.Min(j => j.CreatedOn) })
                        .ToListAsync(cancellationToken).ConfigureAwait(false);
                    return [.. exports.Select(r => new JobQueueTally(r.State, r.Count, r.Oldest, null))];
                case JobQueueNames.Imports:
                    var imports = await context.ImportJobs.AsNoTracking().Where(j => j.TenantId == tenantId).GroupBy(j => j.ImportJobState)
                        .Select(g => new { State = g.Key, Count = g.Count(), Oldest = g.Min(j => j.CreatedOn) })
                        .ToListAsync(cancellationToken).ConfigureAwait(false);
                    return [.. imports.Select(r => new JobQueueTally(r.State, r.Count, r.Oldest, null))];
                default:
                    throw new ArgumentOutOfRangeException(nameof(queueName), "unknown job queue");
            }
        }

        public Task<Domain.Features.Sharing.RecordAccessRequest?> FindAccessRequestAsync(Guid tenantId, Guid recordAccessRequestId, bool lockForUpdate, CancellationToken cancellationToken) =>
            lockForUpdate
                ? context.RecordAccessRequests.FromSqlInterpolated($"SELECT * FROM record_access_requests WHERE tenant_id = {tenantId} AND record_access_request_id = {recordAccessRequestId} FOR UPDATE").AsTracking().FirstOrDefaultAsync(cancellationToken)
                : context.RecordAccessRequests.AsNoTracking().FirstOrDefaultAsync(r => r.TenantId == tenantId && r.RecordAccessRequestId == recordAccessRequestId, cancellationToken);

        public Task<Domain.Features.Sharing.RecordAccessRequest?> FindOpenAccessRequestAsync(Guid tenantId, Guid requesterUserId, Guid formRecordId, CancellationToken cancellationToken) =>
            context.RecordAccessRequests.AsNoTracking().FirstOrDefaultAsync(r => r.TenantId == tenantId && r.RequesterUserId == requesterUserId && r.FormRecordId == formRecordId && r.RequestStatusName == Domain.Features.Sharing.AccessRequestStatuses.Submitted, cancellationToken);

        public Task<int> CountAccessRequestsSubmittedSinceAsync(Guid tenantId, Guid requesterUserId, DateTimeOffset since, CancellationToken cancellationToken) =>
            context.RecordAccessRequests.AsNoTracking().CountAsync(r => r.TenantId == tenantId && r.RequesterUserId == requesterUserId && r.RequestSubmittedOn >= since, cancellationToken);

        public Task<List<Domain.Features.Sharing.RecordAccessRequest>> GetAccessRequestsOfRequesterAsync(Guid tenantId, Guid requesterUserId, DateTimeOffset since, int offset, int limit, CancellationToken cancellationToken)
        {
            var query = context.RecordAccessRequests.AsNoTracking().Where(r => r.TenantId == tenantId && r.RequesterUserId == requesterUserId && r.RequestSubmittedOn >= since);
            return query.OrderByDescending(r => r.RequestSubmittedOn).ThenByDescending(r => r.RecordAccessRequestId).Skip(offset).Take(limit).ToListAsync(cancellationToken);
        }

        public Task<List<Domain.Features.Sharing.RecordAccessRequest>> GetOpenAccessRequestsOfRecordsAsync(Guid tenantId, IReadOnlyCollection<Guid> formRecordIds, DateTimeOffset submittedSince, int limit, CancellationToken cancellationToken) =>
            context.RecordAccessRequests.AsNoTracking()
                .Where(r => r.TenantId == tenantId && r.RequestStatusName == Domain.Features.Sharing.AccessRequestStatuses.Submitted && (r.RequestSubmittedOn >= submittedSince || r.FulfillingRecordShareId != null) && formRecordIds.Contains(r.FormRecordId))
                .OrderBy(r => r.RequestSubmittedOn).ThenBy(r => r.RecordAccessRequestId).Take(limit).ToListAsync(cancellationToken);

        public void AddAccessRequest(Domain.Features.Sharing.RecordAccessRequest request) => context.RecordAccessRequests.Add(request);

        public async Task<bool> AcquireAccessRequestLockAsync(Guid recordAccessRequestId, bool wait, CancellationToken cancellationToken)
        {
            // Two-key form: a fixed class for C11 access requests and 32 bits of the request id. A collision only serializes two requests.
            var objectKey = BitConverter.ToInt32(recordAccessRequestId.ToByteArray(), 12);
            if (wait)
            {
                // Bounded wait (review C11-R6 #3): a request held longer than this is reported as busy instead of tying up pooled connections.
                await context.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '20s'", cancellationToken).ConfigureAwait(false);
                try
                {
                    await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({AccessRequestLockClass}, {objectKey})", cancellationToken).ConfigureAwait(false);
                }
                catch (Npgsql.PostgresException ex) when (ex.SqlState == "55P03")
                {
                    throw new Application.Common.BusinessException("ACCESS_REQUEST_BUSY", 409, "another decision on this access request is in progress; try again");
                }

                return true;
            }

            return await context.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock({AccessRequestLockClass}, {objectKey}) AS \"Value\"").SingleAsync(cancellationToken).ConfigureAwait(false);
        }

        private const int AccessRequestLockClass = 110_011;

        public async Task InsertNotificationIfAbsentAsync(Domain.Features.Notifications.UserNotification n, CancellationToken cancellationToken) =>
            await context.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO user_notifications (user_notification_id, tenant_id, recipient_user_id, notification_kind_name, notification_created_on, target_form_record_id, target_upload_session_id, target_export_job_id, target_import_job_id, source_security_command_id, notification_read_on, notification_dismissed_on)
VALUES ({n.UserNotificationId}, {n.TenantId}, {n.RecipientUserId}, {n.NotificationKindName}, {n.NotificationCreatedOn}, {n.TargetFormRecordId}, {n.TargetUploadSessionId}, {n.TargetExportJobId}, {n.TargetImportJobId}, {n.SourceSecurityCommandId}, NULL, NULL)
ON CONFLICT DO NOTHING", cancellationToken).ConfigureAwait(false);

        public Task<bool> NotificationExistsForCommandAsync(Guid tenantId, Guid recipientUserId, string notificationKindName, Guid sourceSecurityCommandId, CancellationToken cancellationToken) =>
            context.UserNotifications.AsNoTracking().AnyAsync(n => n.TenantId == tenantId && n.RecipientUserId == recipientUserId && n.NotificationKindName == notificationKindName && n.SourceSecurityCommandId == sourceSecurityCommandId, cancellationToken);

        public Task<bool> NotificationExistsForUploadAsync(Guid tenantId, Guid recipientUserId, string notificationKindName, Guid uploadSessionId, CancellationToken cancellationToken) =>
            context.UserNotifications.AsNoTracking().AnyAsync(n => n.TenantId == tenantId && n.RecipientUserId == recipientUserId && n.NotificationKindName == notificationKindName && n.TargetUploadSessionId == uploadSessionId, cancellationToken);

        public Task<List<Domain.Features.Notifications.UserNotification>> GetNotificationsAsync(Guid tenantId, Guid recipientUserId, DateTimeOffset since, int offset, int limit, CancellationToken cancellationToken)
        {
            var query = context.UserNotifications.AsNoTracking().Where(n => n.TenantId == tenantId && n.RecipientUserId == recipientUserId && n.NotificationCreatedOn >= since && n.NotificationDismissedOn == null);
            return query.OrderByDescending(n => n.NotificationCreatedOn).ThenByDescending(n => n.UserNotificationId).Skip(offset).Take(limit).ToListAsync(cancellationToken);
        }

        public Task<Domain.Features.Notifications.UserNotification?> FindNotificationAsync(Guid tenantId, Guid recipientUserId, Guid userNotificationId, CancellationToken cancellationToken) =>
            context.UserNotifications.AsTracking().FirstOrDefaultAsync(n => n.TenantId == tenantId && n.RecipientUserId == recipientUserId && n.UserNotificationId == userNotificationId, cancellationToken);

        public async Task<int> CountUnreadNotificationsAsync(Guid tenantId, Guid recipientUserId, DateTimeOffset since, int cap, CancellationToken cancellationToken) =>
            await context.UserNotifications.AsNoTracking()
                .Where(n => n.TenantId == tenantId && n.RecipientUserId == recipientUserId && n.NotificationCreatedOn >= since && n.NotificationReadOn == null && n.NotificationDismissedOn == null)
                .Take(cap).CountAsync(cancellationToken).ConfigureAwait(false);

        public Task<UserUiPreference?> FindUiPreferenceAsync(Guid userId, CancellationToken cancellationToken) =>
            context.UserUiPreferences.FirstOrDefaultAsync(p => p.UserId == userId, cancellationToken);

        public void AddUiPreference(UserUiPreference preference) => context.UserUiPreferences.Add(preference);

        public Task<OrganizationSetting?> FindOrganizationSettingAsync(Guid tenantId, CancellationToken cancellationToken) =>
            context.OrganizationSettings.FirstOrDefaultAsync(o => o.TenantId == tenantId, cancellationToken);

        public void AddOrganizationSetting(OrganizationSetting setting) => context.OrganizationSettings.Add(setting);

        public Task<UserPreference?> FindUserPreferenceAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
            context.UserPreferences.FirstOrDefaultAsync(p => p.TenantId == tenantId && p.UserId == userId, cancellationToken);

        public void AddUserPreference(UserPreference preference) => context.UserPreferences.Add(preference);

        /// <summary>Escapes LIKE wildcards so user text is matched literally (escape character backslash).</summary>
        private static string LikeEscape(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

        // ---- Exports (Phase C12 WP2/WP3) ----
        private const int ExportSubmissionLockClass = 0x0C12_0001;

        public async Task AcquireExportSubmissionLockAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
        {
            // Two-key form: a fixed class for C12 submissions and 32 bits of (organization, user). A collision only serializes two users.
            var key = BitConverter.ToInt32(System.Security.Cryptography.SHA256.HashData([.. tenantId.ToByteArray(), .. userId.ToByteArray()]), 0);
            await context.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '20s'", cancellationToken).ConfigureAwait(false);
            try
            {
                await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({ExportSubmissionLockClass}, {key})", cancellationToken).ConfigureAwait(false);
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == "55P03")
            {
                throw new Application.Common.BusinessException("EXPORT_BUSY", 409, "another export submission of this user is in progress; try again");
            }
        }

        public Task<int> CountOpenExportJobsAsync(Guid tenantId, Guid userId, DateTimeOffset admittedSince, CancellationToken cancellationToken) =>
            context.ExportJobs.AsNoTracking().CountAsync(j => j.TenantId == tenantId && j.RequestedByUserId == userId
                && (j.ExportJobState == Domain.Features.Exports.ExportJobStates.Admitted || j.ExportJobState == Domain.Features.Exports.ExportJobStates.Generating || j.ExportJobState == Domain.Features.Exports.ExportJobStates.Publishing)
                && (j.AuthorityExportAuthorizationId != null || j.CreatedOn >= admittedSince), cancellationToken);

        public Task<Domain.Features.Exports.ExportJob?> FindExportJobByIdempotencyKeyAsync(Guid tenantId, Guid userId, string idempotencyKey, CancellationToken cancellationToken) =>
            context.ExportJobs.AsTracking().FirstOrDefaultAsync(j => j.TenantId == tenantId && j.RequestedByUserId == userId && j.IdempotencyKeyText == idempotencyKey, cancellationToken);

        public Task<Domain.Features.Exports.ExportJob?> FindExportJobAsync(Guid tenantId, Guid userId, Guid exportJobId, CancellationToken cancellationToken) =>
            context.ExportJobs.AsTracking().FirstOrDefaultAsync(j => j.TenantId == tenantId && j.RequestedByUserId == userId && j.ExportJobId == exportJobId, cancellationToken);

        public Task<List<Domain.Features.Exports.ExportJob>> GetExportJobsOfRequesterAsync(Guid tenantId, Guid userId, DateTimeOffset? beforeCreatedOn, Guid? beforeExportJobId, int limit, CancellationToken cancellationToken)
        {
            var query = context.ExportJobs.AsNoTracking().Where(j => j.TenantId == tenantId && j.RequestedByUserId == userId && j.AuthorityExportAuthorizationId != null);
            if (beforeCreatedOn is { } created && beforeExportJobId is { } id)
            {
                query = query.Where(j => j.CreatedOn < created || (j.CreatedOn == created && j.ExportJobId.CompareTo(id) < 0));
            }

            return query.OrderByDescending(j => j.CreatedOn).ThenByDescending(j => j.ExportJobId).Take(limit).ToListAsync(cancellationToken);
        }

        public void AddExportJob(Domain.Features.Exports.ExportJob job) => context.ExportJobs.Add(job);

        public void AddExportJobRecords(IEnumerable<Domain.Features.Exports.ExportJobRecord> records) => context.ExportJobRecords.AddRange(records);

        public Task<List<Domain.Features.Exports.ExportJobRecord>> GetExportJobRecordsAsync(Guid exportJobId, CancellationToken cancellationToken) =>
            context.ExportJobRecords.AsTracking().Where(r => r.ExportJobId == exportJobId).OrderBy(r => r.RecordSequenceNumber).ToListAsync(cancellationToken);

        public void AddExportJobPart(Domain.Features.Exports.ExportJobPart part) => context.ExportJobParts.Add(part);

        public Task<List<Domain.Features.Exports.ExportJobPart>> GetExportJobPartsAsync(Guid exportJobId, CancellationToken cancellationToken) =>
            context.ExportJobParts.AsTracking().Where(p => p.ExportJobId == exportJobId).OrderBy(p => p.PartSequenceNumber).ThenBy(p => p.PartCreatedOn).ToListAsync(cancellationToken);

        public async Task<bool> TryAcquireExportJobLeaseAsync(Guid exportJobId, string leaseOwner, DateTimeOffset now, DateTimeOffset leaseExpiresOn, CancellationToken cancellationToken) =>
            await context.Database.ExecuteSqlInterpolatedAsync($@"UPDATE export_jobs SET job_lease_owner_text = {leaseOwner}, job_lease_expires_on = {leaseExpiresOn}
WHERE export_job_id = {exportJobId} AND (job_lease_owner_text IS NULL OR job_lease_expires_on IS NULL OR job_lease_expires_on <= {now} OR job_lease_owner_text = {leaseOwner})", cancellationToken).ConfigureAwait(false) == 1;

        public async Task<bool> RenewExportJobLeaseAsync(Guid exportJobId, string leaseOwner, DateTimeOffset now, DateTimeOffset leaseExpiresOn, CancellationToken cancellationToken) =>
            await context.Database.ExecuteSqlInterpolatedAsync($@"UPDATE export_jobs SET job_lease_expires_on = {leaseExpiresOn}
WHERE export_job_id = {exportJobId} AND job_lease_owner_text = {leaseOwner} AND job_lease_expires_on > {now}", cancellationToken).ConfigureAwait(false) == 1;

        public async Task ReleaseExportJobLeaseAsync(Guid exportJobId, string leaseOwner, CancellationToken cancellationToken) =>
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE export_jobs SET job_lease_owner_text = NULL, job_lease_expires_on = NULL WHERE export_job_id = {exportJobId} AND job_lease_owner_text = {leaseOwner}", cancellationToken).ConfigureAwait(false);

        public Task<List<Domain.Features.Exports.ExportJob>> GetExportJobsDueForSweepAsync(DateTimeOffset now, DateTimeOffset staleSubmissionBefore, int limit, CancellationToken cancellationToken) =>
            context.ExportJobs.AsTracking()
                .Where(j => (j.ExportJobState == Domain.Features.Exports.ExportJobStates.Ready && j.ExpiresOn <= now)
                            || ((j.ExportJobState == Domain.Features.Exports.ExportJobStates.Generating || j.ExportJobState == Domain.Features.Exports.ExportJobStates.Publishing || j.ExportJobState == Domain.Features.Exports.ExportJobStates.Admitted) && j.GenerationDeadlineOn <= now)
                            || (j.ExportJobState == Domain.Features.Exports.ExportJobStates.Admitted && j.AuthorityExportAuthorizationId == null && j.CreatedOn <= staleSubmissionBefore))
                .OrderBy(j => j.CreatedOn).Take(limit).ToListAsync(cancellationToken);

        public Task<List<Domain.Features.Exports.ExportJobPart>> GetExportPartsDueForPurgeAsync(DateTimeOffset now, DateTimeOffset uncommittedBefore, IReadOnlyCollection<string> retryableErrorCodes, int limit, CancellationToken cancellationToken) =>
            context.ExportJobParts.AsTracking()
                .Where(p => p.PartPurgedOn == null && ((p.PartCommittedOn == null && p.PartCreatedOn <= uncommittedBefore)
                    || context.ExportJobs.Any(j => j.ExportJobId == p.ExportJobId
                        && (j.ExportJobState == Domain.Features.Exports.ExportJobStates.Cancelled || j.ExportJobState == Domain.Features.Exports.ExportJobStates.Invalidated || j.ExportJobState == Domain.Features.Exports.ExportJobStates.Expired
                            || (j.ExportJobState == Domain.Features.Exports.ExportJobStates.Failed && (j.GenerationDeadlineOn <= now || j.LastErrorCode == null || !retryableErrorCodes.Contains(j.LastErrorCode)))))))
                .OrderBy(p => p.PartCreatedOn).Take(limit).ToListAsync(cancellationToken);

        // ---- Imports (Phase C13 WP2/WP3) ----
        private const int ImportSubmissionLockClass = 0x0C13_0001;
        private const int ImportOrganizationLockClass = 0x0C13_0002;

        private static readonly string[] TerminalImportJobStates =
        [
            Domain.Features.Imports.ImportJobStates.Completed, Domain.Features.Imports.ImportJobStates.PartiallyCompleted, Domain.Features.Imports.ImportJobStates.Failed,
            Domain.Features.Imports.ImportJobStates.Cancelled, Domain.Features.Imports.ImportJobStates.Quarantined, Domain.Features.Imports.ImportJobStates.Stale,
        ];

        public async Task AcquireImportOrganizationLockAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            // A class of its own: the organization's import pacing and duplicate-guarded commits (a hash collision only serializes two organizations).
            var key = BitConverter.ToInt32(System.Security.Cryptography.SHA256.HashData(tenantId.ToByteArray()), 0);
            await context.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '20s'", cancellationToken).ConfigureAwait(false);
            try
            {
                await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({ImportOrganizationLockClass}, {key})", cancellationToken).ConfigureAwait(false);
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == "55P03")
            {
                throw new Application.Common.BusinessException("IMPORT_BUSY", 409, "another import step of this organization is in progress; try again");
            }
        }

        public async Task<DateTimeOffset?> GetImportPacingHorizonAsync(Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken) =>
            await context.ImportJobs.AsNoTracking().Where(j => j.TenantId == tenantId && j.PacingReservedUntil > now)
                .MaxAsync(j => j.PacingReservedUntil, cancellationToken).ConfigureAwait(false);

        public async Task AcquireImportSubmissionLockAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
        {
            // Two-key form, as for exports, with a class of its own for C13 submissions; a collision only serializes two users.
            var key = BitConverter.ToInt32(System.Security.Cryptography.SHA256.HashData([.. tenantId.ToByteArray(), .. userId.ToByteArray()]), 0);
            await context.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '20s'", cancellationToken).ConfigureAwait(false);
            try
            {
                await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({ImportSubmissionLockClass}, {key})", cancellationToken).ConfigureAwait(false);
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == "55P03")
            {
                throw new Application.Common.BusinessException("IMPORT_BUSY", 409, "another import submission of this user is in progress; try again");
            }
        }

        public Task<int> CountOpenImportJobsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
            context.ImportJobs.AsNoTracking().CountAsync(j => j.TenantId == tenantId && j.RequestedByUserId == userId && !TerminalImportJobStates.Contains(j.ImportJobState), cancellationToken);

        public Task<Domain.Features.Imports.ImportJob?> FindImportJobByIdempotencyKeyDigestAsync(Guid tenantId, Guid userId, string idempotencyKeyDigest, CancellationToken cancellationToken) =>
            context.ImportJobs.AsTracking().FirstOrDefaultAsync(j => j.TenantId == tenantId && j.RequestedByUserId == userId && j.IdempotencyKeyDigest == idempotencyKeyDigest, cancellationToken);

        public Task<Domain.Features.Imports.ImportJob?> FindImportJobAsync(Guid tenantId, Guid userId, Guid importJobId, CancellationToken cancellationToken) =>
            context.ImportJobs.AsTracking().FirstOrDefaultAsync(j => j.TenantId == tenantId && j.RequestedByUserId == userId && j.ImportJobId == importJobId, cancellationToken);

        public Task<List<Domain.Features.Imports.ImportJob>> GetImportJobsOfRequesterAsync(Guid tenantId, Guid userId, DateTimeOffset? beforeCreatedOn, Guid? beforeImportJobId, int limit, CancellationToken cancellationToken)
        {
            var query = context.ImportJobs.AsNoTracking().Where(j => j.TenantId == tenantId && j.RequestedByUserId == userId);
            if (beforeCreatedOn is { } created && beforeImportJobId is { } id)
            {
                query = query.Where(j => j.CreatedOn < created || (j.CreatedOn == created && j.ImportJobId.CompareTo(id) < 0));
            }

            return query.OrderByDescending(j => j.CreatedOn).ThenByDescending(j => j.ImportJobId).Take(limit).ToListAsync(cancellationToken);
        }

        public void AddImportJob(Domain.Features.Imports.ImportJob job) => context.ImportJobs.Add(job);

        public void AddImportJobPart(Domain.Features.Imports.ImportJobPart part) => context.ImportJobParts.Add(part);

        public Task<List<Domain.Features.Imports.ImportJobPart>> GetImportJobPartsAsync(Guid importJobId, CancellationToken cancellationToken) =>
            context.ImportJobParts.AsTracking().Where(p => p.ImportJobId == importJobId)
                .OrderBy(p => p.PartContentKindName).ThenBy(p => p.PartSequenceNumber).ThenBy(p => p.PartCreatedOn).ThenBy(p => p.ImportJobPartId).ToListAsync(cancellationToken);

        public Task<Domain.Features.Imports.MigrationImportJob?> FindMigrationImportJobByIdempotencyKeyDigestAsync(Guid tenantId, Guid userId, string idempotencyKeyDigest, CancellationToken cancellationToken) =>
            context.MigrationImportJobs.AsTracking().FirstOrDefaultAsync(j => j.TenantId == tenantId && j.RequestedByUserId == userId && j.IdempotencyKeyDigest == idempotencyKeyDigest, cancellationToken);

        public Task<Domain.Features.Imports.MigrationImportJob?> FindMigrationImportJobAsync(Guid tenantId, Guid userId, Guid migrationImportJobId, CancellationToken cancellationToken) =>
            context.MigrationImportJobs.AsTracking().FirstOrDefaultAsync(j => j.TenantId == tenantId && j.RequestedByUserId == userId && j.MigrationImportJobId == migrationImportJobId, cancellationToken);

        public Task<List<Domain.Features.Imports.MigrationImportJob>> GetMigrationImportJobsOfRequesterAsync(Guid tenantId, Guid userId, int limit, CancellationToken cancellationToken) =>
            context.MigrationImportJobs.AsNoTracking().Where(j => j.TenantId == tenantId && j.RequestedByUserId == userId)
                .OrderByDescending(j => j.CreatedOn).ThenByDescending(j => j.MigrationImportJobId).Take(limit).ToListAsync(cancellationToken);

        public void AddMigrationImportJob(Domain.Features.Imports.MigrationImportJob job) => context.MigrationImportJobs.Add(job);

        public void AddMigrationImportJobPart(Domain.Features.Imports.MigrationImportJobPart part) => context.MigrationImportJobParts.Add(part);

        public Task<List<Domain.Features.Imports.MigrationImportJobPart>> GetMigrationImportJobPartsAsync(Guid migrationImportJobId, CancellationToken cancellationToken) =>
            context.MigrationImportJobParts.AsTracking().Where(p => p.MigrationImportJobId == migrationImportJobId)
                .OrderBy(p => p.PartSequenceNumber).ThenBy(p => p.PartCreatedOn).ThenBy(p => p.MigrationImportJobPartId).ToListAsync(cancellationToken);

        public void AddImportedRecordRevision(Domain.Features.Imports.ImportedRecordRevision revision) => context.ImportedRecordRevisions.Add(revision);

        public Task<List<Domain.Features.Imports.ImportedRecordRevision>> GetImportedRecordRevisionsAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken) =>
            context.ImportedRecordRevisions.AsNoTracking().Where(r => r.TenantId == tenantId && r.FormRecordId == formRecordId).OrderBy(r => r.ContentRevision).ToListAsync(cancellationToken);

        public void AddImportJobRows(IEnumerable<Domain.Features.Imports.ImportJobRow> rows) => context.ImportJobRows.AddRange(rows);

        public Task<List<Domain.Features.Imports.ImportJobRow>> GetImportJobRowsAsync(Guid importJobId, CancellationToken cancellationToken) =>
            context.ImportJobRows.AsTracking().Where(r => r.ImportJobId == importJobId).OrderBy(r => r.ItemOrdinal).ToListAsync(cancellationToken);

        public Task<Domain.Features.Imports.ImportJobRow?> FindImportJobRowAsync(Guid importJobId, string itemPath, CancellationToken cancellationToken) =>
            context.ImportJobRows.AsTracking().SingleOrDefaultAsync(r => r.ImportJobId == importJobId && r.ItemPath == itemPath, cancellationToken);

        // The lease statements touch only the two lease columns (the job guard lets a lease-only update through without a revision change).
        public async Task<bool> TryAcquireImportJobLeaseAsync(Guid importJobId, string leaseOwner, DateTimeOffset now, DateTimeOffset leaseExpiresOn, CancellationToken cancellationToken) =>
            await context.Database.ExecuteSqlInterpolatedAsync($@"UPDATE import_jobs SET job_lease_owner_text = {leaseOwner}, job_lease_expires_on = {leaseExpiresOn}
WHERE import_job_id = {importJobId} AND (job_lease_owner_text IS NULL OR job_lease_expires_on IS NULL OR job_lease_expires_on <= {now} OR job_lease_owner_text = {leaseOwner})", cancellationToken).ConfigureAwait(false) == 1;

        public async Task<bool> RenewImportJobLeaseAsync(Guid importJobId, string leaseOwner, DateTimeOffset now, DateTimeOffset leaseExpiresOn, CancellationToken cancellationToken) =>
            await context.Database.ExecuteSqlInterpolatedAsync($@"UPDATE import_jobs SET job_lease_expires_on = {leaseExpiresOn}
WHERE import_job_id = {importJobId} AND job_lease_owner_text = {leaseOwner} AND job_lease_expires_on > {now}", cancellationToken).ConfigureAwait(false) == 1;

        public async Task ReleaseImportJobLeaseAsync(Guid importJobId, string leaseOwner, CancellationToken cancellationToken) =>
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE import_jobs SET job_lease_owner_text = NULL, job_lease_expires_on = NULL WHERE import_job_id = {importJobId} AND job_lease_owner_text = {leaseOwner}", cancellationToken).ConfigureAwait(false);

        public Task<List<Domain.Features.Imports.ImportJob>> GetImportJobsDueForSweepAsync(DateTimeOffset now, DateTimeOffset erasableTerminalBefore, int limit, CancellationToken cancellationToken) =>
            context.ImportJobs.AsTracking()
                .Where(j => (!TerminalImportJobStates.Contains(j.ImportJobState) && j.ExpiresOn <= now)
                            || (TerminalImportJobStates.Contains(j.ImportJobState) && j.ArtifactsErasedOn == null
                                && (j.TerminalOn <= erasableTerminalBefore || j.StateReasonCode == Application.Features.Imports.ImportErrorCodes.Expired
                                    || j.LastErrorCode == Application.Features.Imports.ImportErrorCodes.Expired)))
                // C-221 (delta review m1): least recently modified first, so a job whose end the sweeper deferred (it touches the job) moves behind the
                // others and cannot keep later expiries and erasures out of the batch.
                .OrderBy(j => j.JobModifiedOn).ThenBy(j => j.ImportJobId).Take(limit).ToListAsync(cancellationToken);

        public Task<List<Domain.Features.Imports.ImportJob>> GetImportJobsAwaitingEvidenceReconciliationAsync(int limit, CancellationToken cancellationToken) =>
            context.ImportJobs.AsTracking()
                // The predicate implies ix_import_jobs_evidence_reconciliation's filter exactly (third AI review minor 1), so the index is usable.
                .Where(j => TerminalImportJobStates.Contains(j.ImportJobState) && j.TerminalOn != null && j.AuthorityImportAuthorizationId != null && j.EvidenceReconciliationStoppedOn == null
                            && (j.OutcomeEvidenceReadOn == null || (j.DuplicateDetectionEnabled && j.LedgerReconciledOn == null)))
                .OrderBy(j => j.EvidenceReconciliationAttemptedOn != null).ThenBy(j => j.EvidenceReconciliationAttemptedOn).ThenBy(j => j.TerminalOn).ThenBy(j => j.ImportJobId)
                .Take(limit).ToListAsync(cancellationToken);

        public Task<List<Domain.Features.Imports.ImportJob>> GetOpenImportJobsWithExpiredLeaseAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) =>
            context.ImportJobs.AsNoTracking()
                .Where(j => !TerminalImportJobStates.Contains(j.ImportJobState) && j.DuplicateDetectionEnabled && j.AuthorityImportAuthorizationId != null
                            && j.JobLeaseOwnerText != null && j.JobLeaseExpiresOn != null && j.JobLeaseExpiresOn <= now)
                .OrderBy(j => j.JobLeaseExpiresOn).ThenBy(j => j.ImportJobId).Take(limit).ToListAsync(cancellationToken);

        public Task<Domain.Features.Imports.ImportJob?> FindImportJobOfTenantAsync(Guid tenantId, Guid importJobId, CancellationToken cancellationToken) =>
            context.ImportJobs.AsTracking().FirstOrDefaultAsync(j => j.TenantId == tenantId && j.ImportJobId == importJobId, cancellationToken);

        public Task<List<Domain.Features.Imports.ImportJob>> GetUnresolvedImportJobsAsync(Guid tenantId, int limit, CancellationToken cancellationToken) =>
            context.ImportJobs.AsNoTracking()
                .Where(j => j.TenantId == tenantId && TerminalImportJobStates.Contains(j.ImportJobState) && j.TerminalOn != null && j.AuthorityImportAuthorizationId != null
                            && (j.OutcomeEvidenceReadOn == null || (j.DuplicateDetectionEnabled && j.LedgerReconciledOn == null)))
                .OrderByDescending(j => j.TerminalOn).ThenByDescending(j => j.ImportJobId).Take(limit).ToListAsync(cancellationToken);

        public async Task<List<(Guid TenantId, Guid FormRecordId)>> GetRegistrationAbandonmentCandidatesAsync(DateTimeOffset registeredBefore, DateTimeOffset recheckAfter, int limit, CancellationToken cancellationToken)
        {
            var checks = context.RecordRegistrationAbandonmentChecks.AsNoTracking();
            var attempts = await context.FormRecordCreationAttempts.AsNoTracking()
                .Where(a => a.CreatedOn < registeredBefore
                            && !context.FormRecords.Any(r => r.TenantId == a.TenantId && r.FormRecordId == a.FormRecordId && r.AcceptedContentChangeOperationId != null)
                            && !checks.Any(c => c.TenantId == a.TenantId && c.FormRecordId == a.FormRecordId
                                                && (c.AbandonmentOutcomeName != "NotEligible" || c.AbandonmentCheckedOn > recheckAfter)))
                .OrderBy(a => a.CreatedOn).Take(limit).Select(a => new { a.TenantId, a.FormRecordId }).ToListAsync(cancellationToken).ConfigureAwait(false);
            var rows = await (from r in context.ImportJobRows.AsNoTracking()
                              join j in context.ImportJobs.AsNoTracking() on r.ImportJobId equals j.ImportJobId
                              where TerminalImportJobStates.Contains(j.ImportJobState) && j.TerminalOn < registeredBefore && r.TenantId == j.TenantId
                                    && r.RowOutcomeCode == Domain.Features.Imports.ImportRowOutcomes.RegisteredNotCommitted && r.CreatedFormRecordId != null
                                    && !checks.Any(c => c.TenantId == r.TenantId && c.FormRecordId == r.CreatedFormRecordId
                                                        && (c.AbandonmentOutcomeName != "NotEligible" || c.AbandonmentCheckedOn > recheckAfter))
                              orderby j.TerminalOn
                              select new { r.TenantId, FormRecordId = r.CreatedFormRecordId!.Value }).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
            return [.. attempts.Select(a => (a.TenantId, a.FormRecordId)).Concat(rows.Select(r => (r.TenantId, r.FormRecordId))).Distinct().Take(limit)];
        }

        public Task<Domain.Features.Imports.RecordRegistrationAbandonmentCheck?> FindRegistrationAbandonmentCheckAsync(Guid tenantId, Guid formRecordId, CancellationToken cancellationToken) =>
            context.RecordRegistrationAbandonmentChecks.AsTracking().FirstOrDefaultAsync(c => c.TenantId == tenantId && c.FormRecordId == formRecordId, cancellationToken);

        public void AddRegistrationAbandonmentCheck(Domain.Features.Imports.RecordRegistrationAbandonmentCheck check) => context.RecordRegistrationAbandonmentChecks.Add(check);

        public Task<List<Domain.Features.Imports.RecordRegistrationAbandonmentCheck>> GetPendingAbandonmentCleanupsAsync(int limit, CancellationToken cancellationToken) =>
            context.RecordRegistrationAbandonmentChecks.AsTracking()
                .Where(c => (c.AbandonmentOutcomeName == "Abandoned" || c.AbandonmentOutcomeName == "AlreadyAbandoned") && c.BusinessCleanupCompletedOn == null)
                .OrderBy(c => c.AbandonmentCheckedOn).Take(limit).ToListAsync(cancellationToken);

        private static readonly string[] NeverCommittedImportRowOutcomes = [.. Domain.Features.Imports.ImportRowOutcomes.NeverCommitted];

        public async Task<List<ImportLedgerMacHolder>> FindImportRowsHoldingLedgerMacAsync(Guid tenantId, Guid itemFormDefinitionId, IReadOnlyCollection<(int MacKeyVersion, string MacHex)> candidates, Guid excludedImportJobId,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(candidates);
            if (candidates.Count == 0)
            {
                return [];
            }

            // Index-backed on (MAC, form) where a MAC is stored: the MAC array is cast to the column's type (character(64)[]), so the comparison is
            // bpchar = bpchar and ix_import_job_rows_ledger_mac is usable whatever type the driver infers for a string[] parameter (third AI
            // review minor 2). The exact (version, MAC) pairs are kept in memory.
            var wanted = candidates.ToHashSet();
            var macs = wanted.Select(c => c.MacHex).Distinct(StringComparer.Ordinal).ToArray();
            var rows = context.ImportJobRows.FromSqlInterpolated(
                $"SELECT * FROM import_job_rows WHERE tenant_id = {tenantId} AND item_form_definition_id = {itemFormDefinitionId} AND source_key_mac_hex IS NOT NULL AND source_key_mac_hex = ANY (CAST({macs} AS character(64)[]))");
            // C-221 (delta review m2): the rows are keyed on their own tenant (the SQL above), and a row whose job names another tenant (a BusinessDb
            // rewrite of import_jobs.tenant_id) is a holder whatever its job's state says, reported as a stopped reconciliation (fail closed: it is
            // always yielded to, IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT), so the rewrite can no longer release the rows' keys in either organization.
            var found = await (from r in rows.AsNoTracking()
                               join j in context.ImportJobs.AsNoTracking() on r.ImportJobId equals j.ImportJobId
                               where r.ImportJobId != excludedImportJobId && !NeverCommittedImportRowOutcomes.Contains(r.RowOutcomeCode)
                                     && (j.TenantId != tenantId || (j.DuplicateDetectionEnabled && (!TerminalImportJobStates.Contains(j.ImportJobState) || j.LedgerReconciledOn == null)))
                               select new { r.ImportJobId, j.ApprovedOn, j.ImportJobState, j.EvidenceReconciliationStoppedOn, TenantMismatch = j.TenantId != tenantId, r.RowOutcomeCode, r.RowIssueCodesJson, r.DuplicateMacKeyVersion, r.SourceKeyMacHex })
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            // Fourth AI review F1: a data error is a possible holder unless it is a yield (its issue codes, parsed here; the MAC match bounds the rows).
            return [.. found.Where(f => f.DuplicateMacKeyVersion is { } version && wanted.Contains((version, f.SourceKeyMacHex!))
                                        && !Application.Features.Imports.ImportErrorCodes.IsDuplicateYield(f.RowOutcomeCode, f.RowIssueCodesJson))
                .Select(f => new ImportLedgerMacHolder(f.ImportJobId, f.ApprovedOn, !f.TenantMismatch && !TerminalImportJobStates.Contains(f.ImportJobState), f.RowOutcomeCode, f.DuplicateMacKeyVersion!.Value, f.SourceKeyMacHex!,
                    f.TenantMismatch || f.EvidenceReconciliationStoppedOn is not null))];
        }

        public Task<List<Domain.Features.Imports.ImportDuplicateMacKey>> GetImportDuplicateMacKeysAsync(Guid tenantId, CancellationToken cancellationToken) =>
            context.ImportDuplicateMacKeys.AsNoTracking().Where(k => k.TenantId == tenantId).OrderBy(k => k.DuplicateMacKeyVersion).ToListAsync(cancellationToken);

        public async Task<bool> TryAddImportDuplicateMacKeyAsync(Domain.Features.Imports.ImportDuplicateMacKey key, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(key);
            return await context.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO import_duplicate_mac_keys (import_duplicate_mac_key_id, tenant_id, duplicate_mac_key_version, wrapped_mac_key_bytes, mac_key_reference, mac_key_created_on)
VALUES ({key.ImportDuplicateMacKeyId}, {key.TenantId}, {key.DuplicateMacKeyVersion}, {key.WrappedMacKeyBytes}, {key.MacKeyReference}, {key.MacKeyCreatedOn})
ON CONFLICT (tenant_id, duplicate_mac_key_version) DO NOTHING", cancellationToken).ConfigureAwait(false) == 1;
        }

        public async Task<List<Domain.Features.Imports.ImportDuplicateKey>> FindImportDuplicateKeysAsync(Guid tenantId, Guid targetFormDefinitionId, string duplicateKeyKindName, IReadOnlyCollection<(int MacKeyVersion, string MacHex)> candidates, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(candidates);
            if (candidates.Count == 0)
            {
                return [];
            }

            // Filter on the MAC set and the versions (index-backed), then keep only the exact (version, MAC) pairs; chunked to bound the parameters.
            var wanted = candidates.ToHashSet();
            var found = new List<Domain.Features.Imports.ImportDuplicateKey>();
            foreach (var chunk in wanted.Select(c => c.MacHex).Distinct(StringComparer.Ordinal).Chunk(1_000))
            {
                var macs = chunk.ToHashSet(StringComparer.Ordinal);
                var versions = wanted.Where(c => macs.Contains(c.MacHex)).Select(c => c.MacKeyVersion).Distinct().ToArray();
                var rows = await context.ImportDuplicateKeys.AsNoTracking()
                    .Where(k => k.TenantId == tenantId && k.TargetFormDefinitionId == targetFormDefinitionId && k.DuplicateKeyKindName == duplicateKeyKindName
                                && versions.Contains(k.DuplicateMacKeyVersion) && chunk.Contains(k.SourceKeyMacHex))
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                found.AddRange(rows.Where(k => wanted.Contains((k.DuplicateMacKeyVersion, k.SourceKeyMacHex))));
            }

            return [.. found.OrderBy(k => k.DuplicateKeyCreatedOn).ThenBy(k => k.ImportDuplicateKeyId)];
        }

        public async Task AddImportDuplicateKeyIfAbsentAsync(Domain.Features.Imports.ImportDuplicateKey key, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(key);
            await context.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO import_duplicate_keys (import_duplicate_key_id, tenant_id, target_form_definition_id, duplicate_key_kind_name, duplicate_mac_key_version, source_key_mac_hex, import_job_id, form_record_id, duplicate_key_created_on)
VALUES ({key.ImportDuplicateKeyId}, {key.TenantId}, {key.TargetFormDefinitionId}, {key.DuplicateKeyKindName}, {key.DuplicateMacKeyVersion}, {key.SourceKeyMacHex}, {key.ImportJobId}, {key.FormRecordId}, {key.DuplicateKeyCreatedOn})
ON CONFLICT (tenant_id, target_form_definition_id, duplicate_key_kind_name, duplicate_mac_key_version, source_key_mac_hex) DO NOTHING", cancellationToken).ConfigureAwait(false);
        }

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            committed = true;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!committed)
                {
                    try
                    {
                        await transaction.RollbackAsync().ConfigureAwait(false);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
            }
            finally
            {
                // PX-C14-1: a rollback failure (for example a broken connection) still propagates, but never keeps the connection.
                try
                {
                    await transaction.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    await context.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }
}
