using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AuthorizationAuthority.Infrastructure.Persistence.Configurations;

/// <summary>Phase C14b (design §3.7; delta-review M5–M8): one head per organization and head key; never deleted, revision only grows.</summary>
public sealed class OrganizationCatalogHeadConfiguration : IEntityTypeConfiguration<OrganizationCatalogHead>
{
    public const string HeadKeys = "'REGION','COUNTRY','ADMINISTRATIVE_DIVISION','TIME_ZONE','LANGUAGE','DATE_FORMAT','NUMBER_FORMAT','LIST_OPTION','FIELD_OPTION','ORGANIZATION_DEFAULTS','LIST_DEPENDENCY','OPTION_AFFINITY'";

    public void Configure(EntityTypeBuilder<OrganizationCatalogHead> builder)
    {
        builder.MapSnakeCase("organization_catalog_heads");
        builder.HasKey(e => e.OrganizationCatalogHeadId);
        builder.Property(e => e.CatalogTypeKey).HasMaxLength(40);
        builder.Property(e => e.HeadProvenanceName).HasMaxLength(40);
        builder.Property(e => e.BaselineProvenanceName).HasMaxLength(40);
        builder.Property(e => e.HeadStateName).HasMaxLength(40);
        builder.HasIndex(e => new { e.OrganizationId, e.CatalogTypeKey }).IsUnique().HasDatabaseName("uq_organization_catalog_head_key");
        builder.HasIndex(e => e.PendingCatalogCommandId).HasDatabaseName("ix_organization_catalog_head_pending_command");
        builder.HasIndex(e => e.CommittedCatalogCommandId).HasDatabaseName("ix_organization_catalog_head_committed_command");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_organization_catalog_head_org");
        builder.HasOne<OrganizationCatalogCommand>().WithMany().HasForeignKey(e => e.CommittedCatalogCommandId).HasConstraintName("fk_organization_catalog_head_committed_command").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OrganizationCatalogCommand>().WithMany().HasForeignKey(e => e.PendingCatalogCommandId).HasConstraintName("fk_organization_catalog_head_pending_command").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_organization_catalog_head_key", $"catalog_type_key IN ({HeadKeys})");
            t.HasCheckConstraint("ck_organization_catalog_head_digest", "octet_length(committed_policy_digest) = 32 AND (previous_policy_digest IS NULL OR octet_length(previous_policy_digest) = 32)");
            t.HasCheckConstraint("ck_organization_catalog_head_committed", "(head_state_name = 'Committed') = (previous_policy_digest IS NOT NULL)");
            t.HasCheckConstraint("ck_organization_catalog_head_revision", "head_revision >= 1");
            t.HasCheckConstraint("ck_organization_catalog_head_state", "head_state_name IN ('Committed','Finalized','RecoveryBlocked')");
            t.HasCheckConstraint("ck_organization_catalog_head_provenance", "head_provenance_name IN ('Command','Attested','TrustOnFirstUse') AND baseline_provenance_name IN ('Command','Attested','TrustOnFirstUse')");
        });
    }
}

/// <summary>Phase C14b: committed catalogue commands (refused commands leave only audit-stream evidence).</summary>
public sealed class OrganizationCatalogCommandConfiguration : IEntityTypeConfiguration<OrganizationCatalogCommand>
{
    public void Configure(EntityTypeBuilder<OrganizationCatalogCommand> builder)
    {
        builder.MapSnakeCase("organization_catalog_commands");
        builder.HasKey(e => e.OrganizationCatalogCommandId);
        builder.Property(e => e.OrganizationCatalogCommandId).ValueGeneratedNever();
        builder.Property(e => e.CommandKindName).HasMaxLength(40);
        builder.Property(e => e.CommandIdempotencyKey).HasMaxLength(128);
        builder.Property(e => e.CommandStateName).HasMaxLength(40);
        builder.Property(e => e.ValidatedHeadRevisionsJson).HasColumnType("jsonb");
        builder.Property(e => e.ReferenceListDependenciesJson).HasColumnType("jsonb");
        builder.Property(e => e.CommandReasonText).HasMaxLength(500);
        builder.Property(e => e.ResolutionReasonCode).HasMaxLength(64);
        builder.HasIndex(e => new { e.OrganizationId, e.CommandIdempotencyKey }).IsUnique().HasFilter("command_idempotency_key IS NOT NULL").HasDatabaseName("uq_organization_catalog_command_idempotency");
        builder.HasIndex(e => new { e.OrganizationId, e.CommandStateName }).HasDatabaseName("ix_organization_catalog_command_state");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_organization_catalog_command_org");
        builder.HasOne<IdentityBinding>().WithMany().HasForeignKey(e => e.ActorIdentityBindingId).HasConstraintName("fk_organization_catalog_command_binding").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_organization_catalog_command_digest", "octet_length(command_request_digest) = 32");
            t.HasCheckConstraint("ck_organization_catalog_command_state", "command_state_name IN ('Prepared','Committed','Finalized','Abandoned','RecoveryBlocked')");
            t.HasCheckConstraint("ck_organization_catalog_command_kind",
                "command_kind_name IN ('OPTION_POLICY_UPDATE','ORGANIZATION_SETTINGS_UPDATE','LIST_CONFIGURATION_UPDATE','LIST_DEPENDENCY_UPDATE','OPTION_AFFINITY_UPDATE','BOOTSTRAP','ONBOARDING','RECONCILIATION')");
            t.HasCheckConstraint("ck_organization_catalog_command_actor",
                "((command_kind_name IN ('BOOTSTRAP','ONBOARDING','RECONCILIATION')) = (actor_identity_binding_id IS NULL)) AND ((actor_identity_binding_id IS NULL) = (command_idempotency_key IS NULL))"
                + " AND ((actor_identity_binding_id IS NULL) = (actor_authority_user_id IS NULL))");
            t.HasCheckConstraint("ck_organization_catalog_command_resolution",
                "(command_state_name IN ('Prepared','Committed')) = (command_resolved_on IS NULL) AND (command_state_name IN ('Prepared','Abandoned')) = (command_committed_on IS NULL)"
                + " AND command_expires_on > command_prepared_on");
        });
    }
}

/// <summary>Phase C14b: the immutable journalled body of every head revision (G14 replayable policy body).</summary>
public sealed class OrganizationCatalogHeadRevisionConfiguration : IEntityTypeConfiguration<OrganizationCatalogHeadRevision>
{
    public void Configure(EntityTypeBuilder<OrganizationCatalogHeadRevision> builder)
    {
        builder.MapSnakeCase("organization_catalog_head_revisions");
        builder.HasKey(e => e.OrganizationCatalogHeadRevisionId);
        builder.Property(e => e.CatalogTypeKey).HasMaxLength(40);
        builder.Property(e => e.PolicyBodyJson).HasColumnType("jsonb");
        builder.Property(e => e.DigestSchemeName).HasMaxLength(40);
        builder.HasIndex(e => new { e.OrganizationCatalogCommandId, e.CatalogTypeKey }).IsUnique().HasDatabaseName("uq_organization_catalog_head_revision_command_key");
        builder.HasIndex(e => new { e.OrganizationId, e.CatalogTypeKey, e.HeadRevision }).HasDatabaseName("ix_organization_catalog_head_revision_number");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_organization_catalog_head_revision_org");
        builder.HasOne<OrganizationCatalogCommand>().WithMany().HasForeignKey(e => e.OrganizationCatalogCommandId).HasConstraintName("fk_organization_catalog_head_revision_command").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_organization_catalog_head_revision_key", $"catalog_type_key IN ({OrganizationCatalogHeadConfiguration.HeadKeys})");
            t.HasCheckConstraint("ck_organization_catalog_head_revision_digest", "octet_length(policy_digest) = 32");
            t.HasCheckConstraint("ck_organization_catalog_head_revision_number", "head_revision >= 1");
            t.HasCheckConstraint("ck_organization_catalog_head_revision_scheme", "digest_scheme_name = 'organization-catalog/v1'");
        });
    }
}

/// <summary>
/// BL-LANG-01 (C-245): the language pack entitlement of an organization, at most one row each. No row means unrestricted. The permitted set
/// is non-empty, contains the fallback language and holds only the ten supported languages; the awaiting set is a subset of it and never
/// holds the fallback language (design §2); a CHECK cannot hold a sub-select, so the guard trigger (migration) also rejects duplicate codes, keeps
/// the identity fixed and makes the revision strictly increase.
/// </summary>
public sealed class OrganizationLanguageEntitlementConfiguration : IEntityTypeConfiguration<OrganizationLanguageEntitlementRow>
{
    private const string Supported = "ARRAY['en','fr','es','it','zh-Hans','de','pt','ar','hi','ru']::text[]";

    public void Configure(EntityTypeBuilder<OrganizationLanguageEntitlementRow> builder)
    {
        builder.MapSnakeCase("organization_language_entitlements");
        builder.HasKey(e => e.OrganizationLanguageEntitlementId);
        builder.Property(e => e.OrganizationLanguageEntitlementId).ValueGeneratedNever();
        builder.Property(e => e.PermittedLanguageCodes).HasColumnName("permitted_language_codes").HasColumnType("text[]");
        builder.Property(e => e.AwaitingEnablementLanguageCodes).HasColumnName("awaiting_enablement_language_codes").HasColumnType("text[]");
        builder.HasIndex(e => e.OrganizationId).IsUnique().HasDatabaseName("uq_organization_language_entitlement_org");
        builder.HasIndex(e => e.ModifiedByPlatformOperatorId).HasDatabaseName("ix_organization_language_entitlement_operator");
        builder.HasOne<OrganizationAuthorizationState>().WithMany().HasForeignKey(e => e.OrganizationId).HasPrincipalKey(o => o.OrganizationId).HasConstraintName("fk_organization_language_entitlement_org");
        builder.HasOne<PlatformOperator>().WithMany().HasForeignKey(e => e.ModifiedByPlatformOperatorId).HasConstraintName("fk_organization_language_entitlement_operator").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_organization_language_entitlement_permitted",
                $"cardinality(permitted_language_codes) BETWEEN 1 AND 10 AND permitted_language_codes <@ {Supported} AND 'en' = ANY(permitted_language_codes)");
            t.HasCheckConstraint("ck_organization_language_entitlement_awaiting",
                "awaiting_enablement_language_codes <@ permitted_language_codes AND NOT ('en' = ANY(awaiting_enablement_language_codes))");
            t.HasCheckConstraint("ck_organization_language_entitlement_revision", "entitlement_revision >= 1");
            t.HasCheckConstraint("ck_organization_language_entitlement_actor", "(modified_by_platform_operator_id IS NULL) <> (modified_by_authority_user_id IS NULL)");
        });
    }
}
