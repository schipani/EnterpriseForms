using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthorizationAuthority.Infrastructure.Persistence.Configurations;

/// <summary>
/// BL-DOCSEC-01 DS-1: the organization document security policy and cut-over state, as one small table rather than columns on
/// organization_authorization_states (that row is locked and rewritten by every command; a separate row keeps the policy's own revision,
/// If-Match and once-only activation guards independent of it). An absent row is the default policy in Phase 1.
/// </summary>
public sealed class OrganizationDocumentSecurityPolicyConfiguration : IEntityTypeConfiguration<OrganizationDocumentSecurityPolicy>
{
    /// <summary>The canonical permitted sets (non-empty, ascending, no duplicates).</summary>
    public const string PermittedSetsSql = "'Secured','Protected','Sealed','Secured,Protected','Secured,Sealed','Protected,Sealed','Secured,Protected,Sealed'";

    public void Configure(EntityTypeBuilder<OrganizationDocumentSecurityPolicy> builder)
    {
        builder.MapSnakeCase("organization_document_security_policies");
        builder.HasKey(e => e.OrganizationDocumentSecurityPolicyId);
        builder.Property(e => e.PermittedDocumentSecurityLevels).HasMaxLength(40);
        builder.Property(e => e.MinimumDocumentSecurityLevel).HasMaxLength(20);
        builder.Property(e => e.EnforcementPhaseName).HasMaxLength(20);
        builder.Property(e => e.EnforcementActivatedByOperatorName).HasMaxLength(200);
        builder.HasIndex(e => e.OrganizationId).IsUnique().HasDatabaseName("uq_organization_document_security_policy_org");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_organization_document_security_policy_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_organization_document_security_policy_permitted", $"permitted_document_security_levels IN ({PermittedSetsSql})");
            t.HasCheckConstraint("ck_organization_document_security_policy_minimum", "minimum_document_security_level IN ('Secured','Protected','Sealed')");
            t.HasCheckConstraint("ck_organization_document_security_policy_revision", "document_security_policy_revision >= 0");
            t.HasCheckConstraint("ck_organization_document_security_policy_phase",
                "(enforcement_phase_name = 'IntentsRecorded' AND enforcement_cut_over_content_revision IS NULL AND enforcement_activated_on IS NULL AND enforcement_activated_by_operator_name IS NULL)"
                + " OR (enforcement_phase_name = 'Enforced' AND enforcement_cut_over_content_revision >= 0 AND enforcement_activated_on IS NOT NULL AND enforcement_activated_by_operator_name IS NOT NULL)");
        });
    }
}

/// <summary>BL-DOCSEC-01 DS-1: Authority-allocated attachment intents (§5.1, §11.1).</summary>
public sealed class DocumentAttachmentIntentConfiguration : IEntityTypeConfiguration<DocumentAttachmentIntent>
{
    public void Configure(EntityTypeBuilder<DocumentAttachmentIntent> builder)
    {
        builder.MapSnakeCase("document_attachment_intents");
        builder.HasKey(e => e.DocumentAttachmentIntentId);
        builder.Property(e => e.IntentKindName).HasMaxLength(20);
        builder.Property(e => e.UploadSessionReference).HasMaxLength(200);
        builder.Property(e => e.IntendedDocumentSecurityLevel).HasMaxLength(20);
        builder.Property(e => e.IntentStateName).HasMaxLength(20);
        builder.Property(e => e.IntentClosureReasonCode).HasMaxLength(60);
        builder.Property(e => e.ImportBindingBasisName).HasMaxLength(20);
        builder.Property(e => e.PendingPinProtectionKeyVersionReference).HasMaxLength(200);
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId, e.IntentStateName }).HasDatabaseName("ix_document_attachment_intent_record");
        builder.HasIndex(e => new { e.OrganizationId, e.FileAttachmentId, e.IntentStateName }).HasDatabaseName("ix_document_attachment_intent_attachment");
        // A new attachment id is allocated once: at most one new-attachment intent (any state) per attachment id in an organization.
        builder.HasIndex(e => new { e.OrganizationId, e.FileAttachmentId }).IsUnique().HasFilter("replaced_attachment_version_number IS NULL").HasDatabaseName("uq_document_attachment_intent_new_attachment");
        builder.HasIndex(e => new { e.IntentStateName, e.IntentExpiresOn }).HasDatabaseName("ix_document_attachment_intent_expiry");
        // C-253 N-2: one attachment per approved import document. Each (document, version) of an import, record and field is consumed at most
        // once (a first version's null replaced version included: NULLS NOT DISTINCT); intents registered before the ordinal existed are not covered.
        builder.HasIndex(e => new { e.OrganizationId, e.ImportAuthorizationId, e.FormRecordId, e.FieldDefinitionId, e.ImportAttachmentOrdinal, e.ReplacedAttachmentVersionNumber })
            .IsUnique().AreNullsDistinct(false)
            .HasFilter("intent_state_name = 'Consumed' AND import_attachment_ordinal IS NOT NULL")
            .HasDatabaseName("uq_document_attachment_intent_import_document");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_document_attachment_intent_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_document_attachment_intent_kind", "intent_kind_name IN ('NewDocument','Replacement','Restore','Import')");
            t.HasCheckConstraint("ck_document_attachment_intent_level", "intended_document_security_level IN ('Secured','Protected','Sealed')");
            t.HasCheckConstraint("ck_document_attachment_intent_state",
                "(intent_state_name = 'Open' AND intent_closed_on IS NULL AND intent_closure_reason_code IS NULL AND consumed_by_content_change_operation_id IS NULL)"
                + " OR (intent_state_name = 'Consumed' AND intent_closed_on IS NOT NULL AND intent_closure_reason_code IS NULL AND consumed_by_content_change_operation_id IS NOT NULL AND bound_content_sha256 IS NOT NULL)"
                + " OR (intent_state_name = 'Abandoned' AND intent_closed_on IS NOT NULL AND intent_closure_reason_code IS NOT NULL AND consumed_by_content_change_operation_id IS NULL)");
            t.HasCheckConstraint("ck_document_attachment_intent_digests",
                "(intent_token_digest IS NULL OR octet_length(intent_token_digest) = 32) AND (bound_content_sha256 IS NULL OR octet_length(bound_content_sha256) = 32)"
                + " AND (import_manifest_digest IS NULL OR octet_length(import_manifest_digest) = 32)");
            t.HasCheckConstraint("ck_document_attachment_intent_shape",
                "(intent_kind_name = 'NewDocument' AND intent_token_digest IS NOT NULL AND replaced_attachment_version_number IS NULL AND restore_source_file_attachment_id IS NULL AND import_authorization_id IS NULL)"
                + " OR (intent_kind_name = 'Replacement' AND intent_token_digest IS NOT NULL AND replaced_attachment_version_number >= 1 AND restore_source_file_attachment_id IS NULL AND import_authorization_id IS NULL)"
                + " OR (intent_kind_name = 'Restore' AND intent_token_digest IS NULL AND bound_content_sha256 IS NOT NULL AND restore_source_file_attachment_id IS NOT NULL AND restore_source_attachment_version_number >= 1 AND import_authorization_id IS NULL)"
                + " OR (intent_kind_name = 'Import' AND intent_token_digest IS NULL AND bound_content_sha256 IS NOT NULL AND (replaced_attachment_version_number IS NULL OR replaced_attachment_version_number >= 1) AND import_authorization_id IS NOT NULL AND import_manifest_digest IS NOT NULL)");
            t.HasCheckConstraint("ck_document_attachment_intent_import_ordinal", "import_attachment_ordinal IS NULL OR (intent_kind_name = 'Import' AND import_attachment_ordinal >= 0)");
            // C-253 AI review item 2: only a later imported version records what bound it (an older intent keeps a null basis).
            t.HasCheckConstraint("ck_document_attachment_intent_import_binding_basis",
                "import_binding_basis_name IS NULL OR (intent_kind_name = 'Import' AND replaced_attachment_version_number IS NOT NULL AND import_binding_basis_name IN ('ProducerChain','Phase1Fallback'))");
            t.HasCheckConstraint("ck_document_attachment_intent_size", "declared_content_size_bytes >= 0 AND intent_expires_on > intent_created_on AND intent_authorization_revision >= 0");
            // BL-DOCSEC-01 DS-2a (§5.2, §10.4): a pending verifier is complete or absent, only on an Open Protected intent (purged when it closes).
            // COALESCE(..., false): a partly missing pending verifier must fail the check, not pass it as unknown.
            t.HasCheckConstraint("ck_document_attachment_intent_pending_pin",
                "COALESCE((pending_pin_protection_lineage_id IS NULL AND pending_pin_secret_verifier IS NULL AND pending_pin_hash_salt IS NULL AND pending_pin_hash_parameters_version IS NULL"
                + " AND pending_pin_protection_key_version IS NULL AND pending_pin_protection_key_version_reference IS NULL AND pending_pin_credential_revision IS NULL)"
                + " OR (intent_state_name = 'Open' AND intended_document_security_level = 'Protected' AND pending_pin_protection_lineage_id IS NOT NULL"
                + " AND octet_length(pending_pin_secret_verifier) = 32 AND octet_length(pending_pin_hash_salt) = 16 AND pending_pin_hash_parameters_version >= 1"
                + " AND pending_pin_protection_key_version >= 1 AND (pending_pin_credential_revision IS NULL OR pending_pin_credential_revision >= 1)), false)");
            t.HasCheckConstraint("ck_document_attachment_intent_bound_pin_revision", "bound_pin_credential_revision IS NULL OR bound_pin_credential_revision >= 1");
        });
    }
}

/// <summary>BL-DOCSEC-01 DS-1: one registration per attachment and organization (§5.1).</summary>
public sealed class DocumentSecurityRegistrationConfiguration : IEntityTypeConfiguration<DocumentSecurityRegistration>
{
    public void Configure(EntityTypeBuilder<DocumentSecurityRegistration> builder)
    {
        builder.MapSnakeCase("document_security_registrations");
        builder.HasKey(e => e.DocumentSecurityRegistrationId);
        builder.Property(e => e.DocumentSecurityLevel).HasMaxLength(20);
        builder.Property(e => e.PinProtectionKeyVersionReference).HasMaxLength(200);
        builder.Property(e => e.PinProtectionStateName).HasMaxLength(20);
        builder.HasIndex(e => new { e.OrganizationId, e.FileAttachmentId }).IsUnique().HasDatabaseName("uq_document_security_registration_attachment");
        builder.HasIndex(e => new { e.OrganizationId, e.PinProtectionLineageId }).HasFilter("pin_protection_lineage_id IS NOT NULL").HasDatabaseName("ix_document_security_registration_lineage");
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId }).HasDatabaseName("ix_document_security_registration_record");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_document_security_registration_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_document_security_registration_level", "document_security_level IN ('Secured','Protected','Sealed')");
            // DS-2a: an owner command may create the registration of an unregistered pre-cut-over document (content revision 0 then).
            t.HasCheckConstraint("ck_document_security_registration_revision", "registration_revision >= 1 AND registered_on_content_revision >= 0 AND pin_credential_revision >= 0");
            t.HasCheckConstraint("ck_document_security_registration_origin",
                "(registered_by_content_change_operation_id IS NOT NULL AND registered_by_security_command_id IS NULL AND registered_on_content_revision >= 1)"
                + " OR (registered_by_content_change_operation_id IS NULL AND registered_by_security_command_id IS NOT NULL)");
            // BL-DOCSEC-01 DS-2a (§5.1): the PIN columns by protection state. Never protected: nothing; Active: a complete verifier; PinResetRequired:
            // Protected and the lineage kept; Removed: Secured, the lineage and the tombstone credential revision kept, no verifier.
            // COALESCE(..., false): a NULL comparison (a missing verifier column) must fail the check, not pass it as unknown.
            t.HasCheckConstraint("ck_document_security_registration_pin",
                "COALESCE((pin_protection_state_name IS NULL AND pin_protection_lineage_id IS NULL AND pin_secret_verifier IS NULL AND pin_hash_salt IS NULL AND pin_hash_parameters_version IS NULL"
                + " AND pin_protection_key_version IS NULL AND pin_protection_key_version_reference IS NULL AND pin_credential_revision = 0 AND document_security_level <> 'Protected')"
                + " OR (pin_protection_state_name = 'Active' AND document_security_level = 'Protected' AND pin_protection_lineage_id IS NOT NULL AND octet_length(pin_secret_verifier) = 32"
                + " AND octet_length(pin_hash_salt) = 16 AND pin_hash_parameters_version >= 1 AND pin_protection_key_version >= 1 AND pin_credential_revision >= 1)"
                + " OR (pin_protection_state_name = 'PinResetRequired' AND document_security_level = 'Protected' AND pin_protection_lineage_id IS NOT NULL AND pin_credential_revision >= 1)"
                + " OR (pin_protection_state_name = 'Removed' AND document_security_level = 'Secured' AND pin_protection_lineage_id IS NOT NULL AND pin_secret_verifier IS NULL AND pin_hash_salt IS NULL"
                + " AND pin_hash_parameters_version IS NULL AND pin_protection_key_version IS NULL AND pin_protection_key_version_reference IS NULL AND pin_credential_revision >= 1), false)");
        });
    }
}

/// <summary>BL-DOCSEC-01 DS-1: the once-written legacy set (§4.3).</summary>
public sealed class DocumentSecurityLegacyAttachmentConfiguration : IEntityTypeConfiguration<DocumentSecurityLegacyAttachment>
{
    public void Configure(EntityTypeBuilder<DocumentSecurityLegacyAttachment> builder)
    {
        builder.MapSnakeCase("document_security_legacy_attachments");
        builder.HasKey(e => e.DocumentSecurityLegacyAttachmentId);
        builder.HasIndex(e => new { e.OrganizationId, e.FileAttachmentId }).IsUnique().HasDatabaseName("uq_document_security_legacy_attachment");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_document_security_legacy_attachment_org");
        builder.ToTable(t => t.HasCheckConstraint("ck_document_security_legacy_attachment_revision", "cut_over_content_revision >= 0"));
    }
}

/// <summary>BL-DOCSEC-01 DS-2a (§5.1, §5.10): session-bound document unlocks. Rows are revoked by update, never deleted.</summary>
public sealed class DocumentAccessUnlockConfiguration : IEntityTypeConfiguration<DocumentAccessUnlock>
{
    public void Configure(EntityTypeBuilder<DocumentAccessUnlock> builder)
    {
        builder.MapSnakeCase("document_access_unlocks");
        builder.HasKey(e => e.DocumentAccessUnlockId);
        builder.Property(e => e.UnlockRevocationReason).HasMaxLength(40);
        builder.HasIndex(e => new { e.OrganizationId, e.FileAttachmentId, e.AuthorityUserId, e.AuthenticatedSessionId }).HasDatabaseName("ix_document_access_unlock_lookup");
        builder.HasIndex(e => new { e.OrganizationId, e.UnlockRevokedOn }).HasDatabaseName("ix_document_access_unlock_org");
        builder.HasIndex(e => e.AuthenticatedSessionId).HasDatabaseName("ix_document_access_unlock_session");
        // DS-2a AI review M-2: one unlock per issuing journal entry (the entry is checked by a deferred constraint trigger).
        builder.HasIndex(e => e.IssuedBySecurityJournalEntryId).IsUnique().HasFilter("issued_by_security_journal_entry_id IS NOT NULL").HasDatabaseName("uq_document_access_unlock_journal_entry");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_document_access_unlock_org");
        builder.HasOne<AuthorizationAuthority.Domain.Features.Sessions.AuthenticatedSession>().WithMany().HasForeignKey(e => e.AuthenticatedSessionId).HasConstraintName("fk_document_access_unlock_session").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_document_access_unlock_revisions",
                "unlock_authorization_revision >= 0 AND unlock_pin_credential_revision >= 1 AND unlock_registration_revision >= 1 AND unlock_record_challenge_policy_version >= 0");
            t.HasCheckConstraint("ck_document_access_unlock_expiry", "unlock_expires_on > unlock_created_on AND unlock_expires_on <= unlock_created_on + interval '30 minutes'");
            t.HasCheckConstraint("ck_document_access_unlock_revocation", "(unlock_revoked_on IS NULL AND unlock_revocation_reason IS NULL) OR (unlock_revoked_on IS NOT NULL AND unlock_revocation_reason IS NOT NULL)");
            t.HasCheckConstraint("ck_document_access_unlock_gate_digest", "unlock_record_gate_digest IS NULL OR octet_length(unlock_record_gate_digest) = 32");
        });
    }
}

/// <summary>BL-DOCSEC-01 DS-2a (§5.4): durable throttle counters, one row per (organization, scope, user, lineage); Guid.Empty where a scope has no user or lineage.</summary>
public sealed class DocumentPinAttemptConfiguration : IEntityTypeConfiguration<DocumentPinAttempt>
{
    public const string ScopesSql = "'UserDocumentWindow','UserDocumentConsecutive','UserOrganizationWindow','UserOrganizationVerifyRequests','DocumentAllUsersAlert','UserPinCreationWindow','OrganizationPinCreationWindow'";

    public void Configure(EntityTypeBuilder<DocumentPinAttempt> builder)
    {
        builder.MapSnakeCase("document_pin_attempts");
        builder.HasKey(e => e.DocumentPinAttemptId);
        builder.Property(e => e.AttemptScopeName).HasMaxLength(40);
        // The conflict target of the atomic reservation (INSERT ... ON CONFLICT ... DO UPDATE ... RETURNING).
        builder.HasIndex(e => new { e.OrganizationId, e.AttemptScopeName, e.AuthorityUserId, e.PinProtectionLineageId }).IsUnique().HasDatabaseName("uq_document_pin_attempt_scope");
        builder.HasIndex(e => new { e.OrganizationId, e.PinProtectionLineageId }).HasDatabaseName("ix_document_pin_attempt_lineage");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_document_pin_attempt_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_document_pin_attempt_scope", $"attempt_scope_name IN ({ScopesSql})");
            t.HasCheckConstraint("ck_document_pin_attempt_count", "attempt_failure_count >= 0");
            t.HasCheckConstraint("ck_document_pin_attempt_block", "user_document_blocked_on IS NULL OR attempt_scope_name = 'UserDocumentConsecutive'");
            t.HasCheckConstraint("ck_document_pin_attempt_alert", "alert_last_raised_on IS NULL OR attempt_scope_name = 'DocumentAllUsersAlert'");
            t.HasCheckConstraint("ck_document_pin_attempt_pending", "attempt_pending_reservation_count >= 0");
        });
    }
}
