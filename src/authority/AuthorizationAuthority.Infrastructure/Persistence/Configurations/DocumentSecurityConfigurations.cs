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
        builder.HasIndex(e => new { e.OrganizationId, e.FileAttachmentId }).IsUnique().HasDatabaseName("uq_document_security_registration_attachment");
        builder.HasIndex(e => new { e.OrganizationId, e.FormRecordId }).HasDatabaseName("ix_document_security_registration_record");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_document_security_registration_org");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_document_security_registration_level", "document_security_level IN ('Secured','Protected','Sealed')");
            t.HasCheckConstraint("ck_document_security_registration_revision", "registration_revision >= 1 AND registered_on_content_revision >= 1");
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
