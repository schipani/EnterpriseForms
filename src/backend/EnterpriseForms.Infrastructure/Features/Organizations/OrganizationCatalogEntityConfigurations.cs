using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EnterpriseForms.Infrastructure.Features.Organizations;

// Phase C14b (WP-0 §3.1–§3.3, §3.7, §5): EF mappings of the global reference catalogues (owner Organizations; seeded from
// ReferenceCatalogSeed, read-only for the runtime role) and of the Authority-headed organization catalogue tables (insert plus the
// row-version state columns; never DELETE; schema-owned guards in migration BusinessC14bOrganizationCatalogues).

/// <summary>Shared SQL of the catalogue tables.</summary>
internal static class CatalogSql
{
    public static string States(IEnumerable<string> states) => string.Join(",", states.Select(s => $"'{s}'"));

    /// <summary>The row-version shape rule (<see cref="CatalogRowVersions.IsWellFormed"/>) for a table whose rows always belong to an organization.</summary>
    public const string TenantRowVersionShape =
        "staged_by_organization_catalog_change_id IS NOT NULL"
        + " AND (row_version_state_name <> 'Superseded' OR retired_by_organization_catalog_change_id IS NOT NULL)"
        + " AND (row_version_state_name NOT IN ('Staged','Abandoned') OR retired_by_organization_catalog_change_id IS NULL)"
        + " AND (retired_by_organization_catalog_change_id IS NULL OR retired_by_organization_catalog_change_id <> staged_by_organization_catalog_change_id)"
        + " AND (row_version_state_name <> 'Staged' OR row_version_resolved_on IS NULL)";

    /// <summary>The same rule for a table that also holds global seeded rows (null tenant: always Effective, never staged or retired).</summary>
    public const string MixedRowVersionShape =
        "(tenant_id IS NULL AND row_version_state_name = 'Effective' AND staged_by_organization_catalog_change_id IS NULL AND retired_by_organization_catalog_change_id IS NULL)"
        + " OR (tenant_id IS NOT NULL AND " + TenantRowVersionShape + ")";

    public static string StateCheck => $"row_version_state_name IN ({States(CatalogRowVersionStates.All)})";

    public static void MapRowVersion<T>(EntityTypeBuilder<T> builder, string table)
        where T : class, ICatalogRowVersion
    {
        builder.Property(r => r.RowVersionStateName).HasMaxLength(20);
        builder.HasOne<OrganizationCatalogChange>().WithMany().HasForeignKey(r => r.StagedByOrganizationCatalogChangeId)
            .HasConstraintName($"fk_{table}_staged_change").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OrganizationCatalogChange>().WithMany().HasForeignKey(r => r.RetiredByOrganizationCatalogChangeId)
            .HasConstraintName($"fk_{table}_retired_change").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => r.StagedByOrganizationCatalogChangeId).HasDatabaseName($"ix_{table}_staged_change");
        builder.HasIndex(r => r.RetiredByOrganizationCatalogChangeId).HasDatabaseName($"ix_{table}_retired_change").HasFilter("retired_by_organization_catalog_change_id IS NOT NULL");
    }

    /// <summary>Restricting foreign keys of the typed reference columns a table maps.</summary>
    public static void MapTypedReferences<T>(EntityTypeBuilder<T> builder, string table, IReadOnlyList<string> keys)
        where T : class, ICatalogTypedReference
    {
        builder.Property(r => r.CatalogTypeKey).HasMaxLength(32);
        foreach (var key in CatalogTypeKeys.All.Where(k => !keys.Contains(k)))
        {
            builder.Ignore(key switch
            {
                CatalogTypeKeys.ListOption => nameof(ICatalogTypedReference.OptionListItemId),
                CatalogTypeKeys.FieldOption => nameof(ICatalogTypedReference.FieldOptionId),
                _ => throw new InvalidOperationException("only list and field option references may be unmapped"),
            });
        }

        if (keys.Contains(CatalogTypeKeys.Region))
        {
            builder.HasOne<GeographicRegion>().WithMany().HasForeignKey(r => r.GeographicRegionId).HasConstraintName($"fk_{table}_region").OnDelete(DeleteBehavior.Restrict);
        }

        builder.HasOne<Country>().WithMany().HasForeignKey(r => r.CountryId).HasConstraintName($"fk_{table}_country").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AdministrativeDivision>().WithMany().HasForeignKey(r => r.AdministrativeDivisionId).HasConstraintName($"fk_{table}_division").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CatalogTimeZone>().WithMany().HasForeignKey(r => r.TimeZoneCatalogId).HasConstraintName($"fk_{table}_time_zone").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SupportedLanguage>().WithMany().HasForeignKey(r => r.SupportedLanguageId).HasConstraintName($"fk_{table}_language").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<DateFormatPreset>().WithMany().HasForeignKey(r => r.DateFormatPresetId).HasConstraintName($"fk_{table}_date_format").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<NumberFormatPreset>().WithMany().HasForeignKey(r => r.NumberFormatPresetId).HasConstraintName($"fk_{table}_number_format").OnDelete(DeleteBehavior.Restrict);
        if (keys.Contains(CatalogTypeKeys.ListOption))
        {
            builder.HasOne<OptionListItem>().WithMany().HasForeignKey(r => r.OptionListItemId).HasConstraintName($"fk_{table}_list_item").OnDelete(DeleteBehavior.Restrict);
        }

        if (keys.Contains(CatalogTypeKeys.FieldOption))
        {
            builder.HasOne<FieldOption>().WithMany().HasForeignKey(r => r.FieldOptionId).HasConstraintName($"fk_{table}_field_option").OnDelete(DeleteBehavior.Restrict);
        }
    }

    /// <summary>The typed reference properties of a mapped key set, in key order (index columns).</summary>
    public static string[] ReferenceProperties(IReadOnlyList<string> keys) => [.. keys.Select(k => k switch
    {
        CatalogTypeKeys.Region => nameof(ICatalogTypedReference.GeographicRegionId),
        CatalogTypeKeys.Country => nameof(ICatalogTypedReference.CountryId),
        CatalogTypeKeys.AdministrativeDivision => nameof(ICatalogTypedReference.AdministrativeDivisionId),
        CatalogTypeKeys.TimeZone => nameof(ICatalogTypedReference.TimeZoneCatalogId),
        CatalogTypeKeys.Language => nameof(ICatalogTypedReference.SupportedLanguageId),
        CatalogTypeKeys.DateFormat => nameof(ICatalogTypedReference.DateFormatPresetId),
        CatalogTypeKeys.NumberFormat => nameof(ICatalogTypedReference.NumberFormatPresetId),
        CatalogTypeKeys.ListOption => nameof(ICatalogTypedReference.OptionListItemId),
        _ => nameof(ICatalogTypedReference.FieldOptionId),
    })];
}

public sealed class GeographicRegionConfiguration : IEntityTypeConfiguration<GeographicRegion>
{
    public void Configure(EntityTypeBuilder<GeographicRegion> builder)
    {
        builder.MapSnakeCase("geographic_regions");
        builder.HasKey(r => r.GeographicRegionId);
        builder.Property(r => r.RegionCode).HasMaxLength(32);
        builder.Property(r => r.LegacyRegionCode).HasMaxLength(32);
        builder.HasIndex(r => r.RegionCode).IsUnique().HasDatabaseName("uq_geographic_regions_code");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_geographic_regions_code", "region_code ~ '^[A-Z][A-Z_]{1,31}$' AND char_length(legacy_region_code) > 0");
            t.HasCheckConstraint("ck_geographic_regions_sort", "display_sort_order >= 0 AND (top_level_choice_sort_order IS NULL OR top_level_choice_sort_order >= 1)");
        });
        builder.HasData(ReferenceCatalogSeed.GeographicRegions);
    }
}

public sealed class CountryConfiguration : IEntityTypeConfiguration<Country>
{
    public void Configure(EntityTypeBuilder<Country> builder)
    {
        builder.MapSnakeCase("countries");
        builder.HasKey(c => c.CountryId);
        builder.Property(c => c.CountryCode).HasMaxLength(2).IsFixedLength();
        builder.HasAlternateKey(c => c.CountryCode).HasName("uq_countries_country_code");
        builder.HasOne<GeographicRegion>().WithMany().HasForeignKey(c => c.GeographicRegionId).HasConstraintName("fk_countries_region").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_countries_code", "country_code ~ '^[A-Z]{2}$'");
            t.HasCheckConstraint("ck_countries_sort", "display_sort_order >= 0 AND (top_level_choice_sort_order IS NULL OR top_level_choice_sort_order >= 1)");
        });
        builder.HasData(ReferenceCatalogSeed.Countries);
    }
}

public sealed class AdministrativeDivisionConfiguration : IEntityTypeConfiguration<AdministrativeDivision>
{
    public void Configure(EntityTypeBuilder<AdministrativeDivision> builder)
    {
        builder.MapSnakeCase("administrative_divisions");
        builder.HasKey(d => d.AdministrativeDivisionId);
        builder.Property(d => d.DivisionCode).HasMaxLength(8);
        builder.Property(d => d.DivisionTypeName).HasMaxLength(32);
        builder.HasIndex(d => d.DivisionCode).IsUnique().HasDatabaseName("uq_administrative_divisions_code");
        builder.HasIndex(d => new { d.CountryId, d.DisplaySortOrder }).HasDatabaseName("ix_administrative_divisions_country_sort");
        builder.HasOne<Country>().WithMany().HasForeignKey(d => d.CountryId).HasConstraintName("fk_administrative_divisions_country").OnDelete(DeleteBehavior.Restrict);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_administrative_divisions_code", "division_code ~ '^[A-Z]{2}-[A-Z0-9]{1,3}$'");
            t.HasCheckConstraint("ck_administrative_divisions_type", $"division_type_name IN ({CatalogSql.States(AdministrativeDivisionTypes.All)})");
            t.HasCheckConstraint("ck_administrative_divisions_sort", "display_sort_order >= 0");
        });
        builder.HasData(ReferenceCatalogSeed.AdministrativeDivisions);
    }
}

public sealed class SupportedLanguageConfiguration : IEntityTypeConfiguration<SupportedLanguage>
{
    public void Configure(EntityTypeBuilder<SupportedLanguage> builder)
    {
        builder.MapSnakeCase("supported_languages");
        builder.HasKey(l => l.SupportedLanguageId);
        builder.Property(l => l.LanguageCode).HasMaxLength(16);
        builder.Property(l => l.NativeLanguageName).HasMaxLength(64);
        builder.HasAlternateKey(l => l.LanguageCode).HasName("uq_supported_languages_language_code");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_supported_languages_code", "language_code ~ '^[a-z]{2,3}(-[A-Z][a-z]{3})?$'");
            t.HasCheckConstraint("ck_supported_languages_name", "char_length(native_language_name) > 0");
            t.HasCheckConstraint("ck_supported_languages_sort", "display_sort_order >= 0");
        });
        builder.HasData(ReferenceCatalogSeed.SupportedLanguages);
    }
}

public sealed class CatalogTimeZoneConfiguration : IEntityTypeConfiguration<CatalogTimeZone>
{
    public void Configure(EntityTypeBuilder<CatalogTimeZone> builder)
    {
        builder.MapSnakeCase("time_zone_catalog");
        builder.HasKey(z => z.TimeZoneCatalogId);
        builder.Property(z => z.IanaTimeZoneId).HasMaxLength(64);
        builder.HasAlternateKey(z => z.IanaTimeZoneId).HasName("uq_time_zone_catalog_iana_time_zone_id");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_time_zone_catalog_identifier", "iana_time_zone_id ~ '^[A-Za-z][A-Za-z0-9_+/-]{1,63}$'");
            t.HasCheckConstraint("ck_time_zone_catalog_sort", "time_zone_sort_order >= 0");
        });
        builder.HasData(ReferenceCatalogSeed.TimeZones);
    }
}

public sealed class TimeZoneGeographicMappingConfiguration : IEntityTypeConfiguration<TimeZoneGeographicMapping>
{
    public void Configure(EntityTypeBuilder<TimeZoneGeographicMapping> builder)
    {
        builder.MapSnakeCase("time_zone_geographic_mappings");
        builder.HasKey(m => m.TimeZoneGeographicMappingId);
        builder.Property(m => m.MappingSourceName).HasMaxLength(32);
        builder.HasOne<CatalogTimeZone>().WithMany().HasForeignKey(m => m.TimeZoneCatalogId).HasConstraintName("fk_time_zone_geographic_mappings_time_zone").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Country>().WithMany().HasForeignKey(m => m.CountryId).HasConstraintName("fk_time_zone_geographic_mappings_country").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GeographicRegion>().WithMany().HasForeignKey(m => m.GeographicRegionId).HasConstraintName("fk_time_zone_geographic_mappings_region").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(m => new { m.TimeZoneCatalogId, m.CountryId, m.GeographicRegionId }).IsUnique().AreNullsDistinct(false).HasDatabaseName("uq_time_zone_geographic_mappings_target");
        builder.HasIndex(m => m.CountryId).HasDatabaseName("ix_time_zone_geographic_mappings_country");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_time_zone_geographic_mappings_target", "num_nonnulls(country_id, geographic_region_id) = 1");
            t.HasCheckConstraint("ck_time_zone_geographic_mappings_source", $"mapping_source_name IN ({CatalogSql.States(TimeZoneMappingSources.All)})");
            t.HasCheckConstraint("ck_time_zone_geographic_mappings_sort", "mapping_sort_order >= 0");
        });
        builder.HasData(ReferenceCatalogSeed.TimeZoneGeographicMappings);
    }
}

public sealed class DateFormatPresetConfiguration : IEntityTypeConfiguration<DateFormatPreset>
{
    public void Configure(EntityTypeBuilder<DateFormatPreset> builder)
    {
        builder.MapSnakeCase("date_format_presets");
        builder.HasKey(p => p.DateFormatPresetId);
        builder.Property(p => p.DateFormatPresetKey).HasMaxLength(32);
        builder.Property(p => p.IntlLocaleTag).HasMaxLength(16);
        builder.Property(p => p.DateMonthStyleName).HasMaxLength(16);
        builder.Property(p => p.DateHourCycleCode).HasMaxLength(4);
        builder.HasAlternateKey(p => p.DateFormatPresetKey).HasName("uq_date_format_presets_key");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_date_format_presets_key", "date_format_preset_key ~ '^[a-z0-9][a-z0-9-]{0,31}$'");
            t.HasCheckConstraint("ck_date_format_presets_options", "date_month_style_name IN ('2-digit','numeric','short','long') AND date_hour_cycle_code IN ('h11','h12','h23','h24') AND char_length(intl_locale_tag) > 0");
            t.HasCheckConstraint("ck_date_format_presets_sort", "display_sort_order >= 0");
        });
        builder.HasData(ReferenceCatalogSeed.DateFormatPresets);
    }
}

public sealed class NumberFormatPresetConfiguration : IEntityTypeConfiguration<NumberFormatPreset>
{
    public void Configure(EntityTypeBuilder<NumberFormatPreset> builder)
    {
        builder.MapSnakeCase("number_format_presets");
        builder.HasKey(p => p.NumberFormatPresetId);
        builder.Property(p => p.NumberFormatPresetKey).HasMaxLength(32);
        builder.Property(p => p.IntlLocaleTag).HasMaxLength(16);
        builder.Property(p => p.NumberExampleText).HasMaxLength(32);
        builder.HasAlternateKey(p => p.NumberFormatPresetKey).HasName("uq_number_format_presets_key");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_number_format_presets_key", "number_format_preset_key ~ '^[a-z0-9][a-z0-9-]{0,31}$' AND char_length(intl_locale_tag) > 0");
            t.HasCheckConstraint("ck_number_format_presets_sort", "display_sort_order >= 0");
        });
        builder.HasData(ReferenceCatalogSeed.NumberFormatPresets);
    }
}

public sealed class ReferenceCatalogNameConfiguration : IEntityTypeConfiguration<ReferenceCatalogName>
{
    public void Configure(EntityTypeBuilder<ReferenceCatalogName> builder)
    {
        builder.MapSnakeCase("reference_catalog_names");
        builder.HasKey(n => n.ReferenceCatalogNameId);
        CatalogSql.MapTypedReferences(builder, "reference_catalog_names", CatalogTypeKeys.Named);
        builder.Property(n => n.LanguageCode).HasMaxLength(16);
        builder.Property(n => n.LocalizedDisplayName).HasMaxLength(200);
        builder.HasIndex([nameof(ReferenceCatalogName.CatalogTypeKey), .. CatalogSql.ReferenceProperties(CatalogTypeKeys.Named), nameof(ReferenceCatalogName.LanguageCode)])
            .IsUnique().AreNullsDistinct(false).HasDatabaseName("uq_reference_catalog_names_entry_language");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_reference_catalog_names_reference", CatalogTypedReferences.CheckConstraintSql(CatalogTypeKeys.Named));
            t.HasCheckConstraint("ck_reference_catalog_names_language", "language_code ~ '^[a-z]{2,3}(-[A-Z][a-z]{3})?$'");
            t.HasCheckConstraint("ck_reference_catalog_names_name", "char_length(btrim(localized_display_name)) > 0");
        });
        builder.HasData(ReferenceCatalogSeed.Names);
    }
}

public sealed class OptionGeographicAffinityConfiguration : IEntityTypeConfiguration<OptionGeographicAffinity>
{
    public void Configure(EntityTypeBuilder<OptionGeographicAffinity> builder)
    {
        const string Table = "option_geographic_affinities";
        builder.MapSnakeCase(Table);
        builder.HasKey(a => a.OptionGeographicAffinityId);
        CatalogSql.MapTypedReferences(builder, Table, CatalogTypeKeys.AffinityEntries);
        CatalogSql.MapRowVersion(builder, Table);
        builder.Property(a => a.AffinityBasisText).HasMaxLength(200);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(a => a.TenantId).HasConstraintName("fk_option_geographic_affinities_tenant").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Country>().WithMany().HasForeignKey(a => a.AffinityCountryId).HasConstraintName("fk_option_geographic_affinities_affinity_country").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GeographicRegion>().WithMany().HasForeignKey(a => a.AffinityGeographicRegionId).HasConstraintName("fk_option_geographic_affinities_affinity_region").OnDelete(DeleteBehavior.Restrict);
        string[] natural = [nameof(OptionGeographicAffinity.TenantId), nameof(OptionGeographicAffinity.CatalogTypeKey), .. CatalogSql.ReferenceProperties(CatalogTypeKeys.AffinityEntries),
            nameof(OptionGeographicAffinity.AffinityCountryId), nameof(OptionGeographicAffinity.AffinityGeographicRegionId)];
        builder.HasIndex(natural, "uq_option_geographic_affinities_effective").IsUnique().AreNullsDistinct(false).HasFilter("row_version_state_name = 'Effective'");
        builder.HasIndex(natural, "uq_option_geographic_affinities_staged").IsUnique().AreNullsDistinct(false).HasFilter("row_version_state_name = 'Staged'");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_option_geographic_affinities_reference", CatalogTypedReferences.CheckConstraintSql(CatalogTypeKeys.AffinityEntries));
            t.HasCheckConstraint("ck_option_geographic_affinities_target", "num_nonnulls(affinity_country_id, affinity_geographic_region_id) = 1");
            t.HasCheckConstraint("ck_option_geographic_affinities_values", "affinity_priority >= 0 AND affinity_revision >= 1 AND (affinity_basis_text IS NULL OR char_length(affinity_basis_text) > 0)");
            t.HasCheckConstraint("ck_option_geographic_affinities_state", CatalogSql.StateCheck);
            t.HasCheckConstraint("ck_option_geographic_affinities_row_version", CatalogSql.MixedRowVersionShape);
        });
        builder.HasData(ReferenceCatalogSeed.GlobalAffinities);
    }
}

public sealed class OrganizationCatalogChangeConfiguration : IEntityTypeConfiguration<OrganizationCatalogChange>
{
    public void Configure(EntityTypeBuilder<OrganizationCatalogChange> builder)
    {
        builder.MapSnakeCase("organization_catalog_changes");
        builder.HasKey(c => c.OrganizationCatalogChangeId);
        builder.Property(c => c.CatalogChangeKindName).HasMaxLength(40);
        builder.Property(c => c.CandidateHeadEntriesJson).HasColumnType("jsonb");
        builder.Property(c => c.IdempotencyKeyDigest).HasMaxLength(64).IsFixedLength();
        builder.Property(c => c.ChangeReasonText).HasMaxLength(500);
        builder.Property(c => c.ChangeStateName).HasMaxLength(20);
        builder.Property(c => c.SuccessAuditEntriesJson).HasColumnType("jsonb");
        builder.HasOne<Tenant>().WithMany().HasForeignKey(c => c.TenantId).HasConstraintName("fk_organization_catalog_changes_tenant").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => new { c.TenantId, c.IdempotencyKeyDigest }).IsUnique().HasDatabaseName("uq_organization_catalog_changes_idempotency");
        builder.HasIndex(c => new { c.TenantId, c.ChangeStateName, c.ChangeStagedOn }).HasDatabaseName("ix_organization_catalog_changes_tenant_state");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_organization_catalog_changes_kind", $"catalog_change_kind_name IN ({CatalogSql.States(CatalogChangeKinds.All)})");
            t.HasCheckConstraint("ck_organization_catalog_changes_state", $"change_state_name IN ({CatalogSql.States(CatalogChangeStates.All)})");
            t.HasCheckConstraint("ck_organization_catalog_changes_resolution", "(change_state_name = 'Staged') = (change_resolved_on IS NULL)");
            t.HasCheckConstraint("ck_organization_catalog_changes_entries", "jsonb_typeof(candidate_head_entries_json) = 'array' AND jsonb_array_length(candidate_head_entries_json) >= 1");
            t.HasCheckConstraint("ck_organization_catalog_changes_idempotency", "idempotency_key_digest ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_organization_catalog_changes_reason", "change_reason_text IS NULL OR char_length(btrim(change_reason_text)) > 0");
            t.HasCheckConstraint("ck_organization_catalog_changes_success_audit", "success_audit_entries_json IS NULL OR jsonb_typeof(success_audit_entries_json) = 'object'");
        });
    }
}

public sealed class OrganizationCatalogOptionPolicyConfiguration : IEntityTypeConfiguration<OrganizationCatalogOptionPolicy>
{
    public void Configure(EntityTypeBuilder<OrganizationCatalogOptionPolicy> builder)
    {
        const string Table = "organization_catalog_option_policies";
        builder.MapSnakeCase(Table);
        builder.HasKey(p => p.OrganizationCatalogOptionPolicyId);
        CatalogSql.MapTypedReferences(builder, Table, CatalogTypeKeys.All);
        CatalogSql.MapRowVersion(builder, Table);
        builder.Property(p => p.PolicyReasonText).HasMaxLength(500);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(p => p.TenantId).HasConstraintName("fk_organization_catalog_option_policies_tenant").OnDelete(DeleteBehavior.Restrict);
        string[] natural = [nameof(OrganizationCatalogOptionPolicy.TenantId), nameof(OrganizationCatalogOptionPolicy.CatalogTypeKey), .. CatalogSql.ReferenceProperties(CatalogTypeKeys.All)];
        builder.HasIndex(natural, "uq_organization_catalog_option_policies_effective").IsUnique().AreNullsDistinct(false).HasFilter("row_version_state_name = 'Effective'");
        builder.HasIndex(natural, "uq_organization_catalog_option_policies_staged").IsUnique().AreNullsDistinct(false).HasFilter("row_version_state_name = 'Staged'");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_organization_catalog_option_policies_reference", CatalogTypedReferences.CheckConstraintSql(CatalogTypeKeys.All));
            t.HasCheckConstraint("ck_organization_catalog_option_policies_values", "policy_revision >= 1 AND (policy_reason_text IS NULL OR char_length(btrim(policy_reason_text)) > 0)");
            t.HasCheckConstraint("ck_organization_catalog_option_policies_state", CatalogSql.StateCheck);
            t.HasCheckConstraint("ck_organization_catalog_option_policies_row_version", CatalogSql.TenantRowVersionShape);
        });
    }
}

public sealed class OrganizationListConfigurationConfiguration : IEntityTypeConfiguration<OrganizationListConfiguration>
{
    public void Configure(EntityTypeBuilder<OrganizationListConfiguration> builder)
    {
        const string Table = "organization_list_configurations";
        builder.MapSnakeCase(Table);
        builder.HasKey(c => c.OrganizationListConfigurationId);
        CatalogSql.MapRowVersion(builder, Table);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(c => c.TenantId).HasConstraintName("fk_organization_list_configurations_tenant").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OptionList>().WithMany().HasForeignKey(c => c.OptionListId).HasConstraintName("fk_organization_list_configurations_list").OnDelete(DeleteBehavior.Restrict);

        // The default item belongs to the configured list (composite key on option_list_items; MATCH SIMPLE: no default = no check).
        builder.HasOne<OptionListItem>().WithMany().HasForeignKey(c => new { c.OptionListId, c.DefaultOptionListItemId })
            .HasPrincipalKey(i => new { i.OptionListId, i.OptionListItemId }).HasConstraintName("fk_organization_list_configurations_default_item").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => new { c.TenantId, c.OptionListId }, "uq_organization_list_configurations_effective").IsUnique().HasFilter("row_version_state_name = 'Effective'");
        builder.HasIndex(c => new { c.TenantId, c.OptionListId }, "uq_organization_list_configurations_staged").IsUnique().HasFilter("row_version_state_name = 'Staged'");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_organization_list_configurations_revision", "list_configuration_revision >= 1");
            t.HasCheckConstraint("ck_organization_list_configurations_state", CatalogSql.StateCheck);
            t.HasCheckConstraint("ck_organization_list_configurations_row_version", CatalogSql.TenantRowVersionShape);
        });
    }
}

public sealed class ListOptionDependencyConfiguration : IEntityTypeConfiguration<ListOptionDependency>
{
    public void Configure(EntityTypeBuilder<ListOptionDependency> builder)
    {
        const string Table = "list_option_dependencies";
        builder.MapSnakeCase(Table);
        builder.HasKey(d => d.ListOptionDependencyId);
        CatalogSql.MapRowVersion(builder, Table);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(d => d.TenantId).HasConstraintName("fk_list_option_dependencies_tenant").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OptionListItem>().WithMany().HasForeignKey(d => d.ParentOptionListItemId).HasConstraintName("fk_list_option_dependencies_parent").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OptionListItem>().WithMany().HasForeignKey(d => d.ChildOptionListItemId).HasConstraintName("fk_list_option_dependencies_child").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(d => new { d.TenantId, d.ParentOptionListItemId, d.ChildOptionListItemId }, "uq_list_option_dependencies_effective").IsUnique().AreNullsDistinct(false)
            .HasFilter("row_version_state_name = 'Effective'");
        builder.HasIndex(d => new { d.TenantId, d.ParentOptionListItemId, d.ChildOptionListItemId }, "uq_list_option_dependencies_staged").IsUnique().AreNullsDistinct(false)
            .HasFilter("row_version_state_name = 'Staged'");
        builder.HasIndex(d => new { d.ParentOptionListItemId, d.DependencySortOrder }).HasDatabaseName("ix_list_option_dependencies_parent");
        builder.HasIndex(d => d.ChildOptionListItemId).HasDatabaseName("ix_list_option_dependencies_child");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_list_option_dependencies_not_self", "parent_option_list_item_id <> child_option_list_item_id");
            t.HasCheckConstraint("ck_list_option_dependencies_values", "dependency_sort_order >= 0 AND dependency_revision >= 1 AND (tenant_id IS NULL) = (created_by_user_id IS NULL)");
            t.HasCheckConstraint("ck_list_option_dependencies_state", CatalogSql.StateCheck);
            t.HasCheckConstraint("ck_list_option_dependencies_row_version", CatalogSql.MixedRowVersionShape);
        });
        builder.HasData(ReferenceCatalogSeed.GlobalDependencies);
    }
}

public sealed class OrganizationSettingCandidateConfiguration : IEntityTypeConfiguration<OrganizationSettingCandidate>
{
    public void Configure(EntityTypeBuilder<OrganizationSettingCandidate> builder)
    {
        builder.MapSnakeCase("organization_setting_candidates");
        builder.HasKey(c => c.OrganizationSettingCandidateId);
        OrganizationDefaultsMapping.Map(builder, "organization_setting_candidates");
        builder.Property(c => c.CandidateStateName).HasMaxLength(20);
        builder.HasOne<Tenant>().WithMany().HasForeignKey(c => c.TenantId).HasConstraintName("fk_organization_setting_candidates_tenant").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OrganizationCatalogChange>().WithMany().HasForeignKey(c => c.OrganizationCatalogChangeId)
            .HasConstraintName("fk_organization_setting_candidates_change").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => c.OrganizationCatalogChangeId).IsUnique().HasDatabaseName("uq_organization_setting_candidates_change");
        builder.HasIndex(c => c.TenantId).IsUnique().HasFilter("candidate_state_name = 'Staged'").HasDatabaseName("uq_organization_setting_candidates_staged");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_organization_setting_candidates_state", $"candidate_state_name IN ({CatalogSql.States(OrganizationSettingCandidateStates.All)})");
            t.HasCheckConstraint("ck_organization_setting_candidates_resolution", "(candidate_state_name = 'Staged') = (candidate_resolved_on IS NULL)");
            t.HasCheckConstraint("ck_organization_setting_candidates_revision", "expected_setting_revision >= 0");
        });
    }
}

/// <summary>The natural-key foreign keys of organization defaults (settings rows and their candidates) to the reference tables.</summary>
internal static class OrganizationDefaultsMapping
{
    /// <summary>Maps the six default columns (same property names on both entity types) and their foreign keys.</summary>
    public static void Map<T>(EntityTypeBuilder<T> builder, string table)
        where T : class
    {
        builder.Property("DefaultCountryCode").HasMaxLength(2).IsFixedLength();
        builder.Property("DefaultIanaTimeZoneId").HasMaxLength(64);
        builder.Property("DefaultLanguageCode").HasMaxLength(12);
        builder.Property("DefaultDateFormatPresetKey").HasMaxLength(32);
        builder.Property("DefaultNumberFormatPresetKey").HasMaxLength(32);
        builder.HasOne<Country>().WithMany().HasForeignKey("DefaultCountryCode").HasPrincipalKey(nameof(Country.CountryCode)).HasConstraintName($"fk_{table}_country").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GeographicRegion>().WithMany().HasForeignKey("DefaultRegionId").HasConstraintName($"fk_{table}_region").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CatalogTimeZone>().WithMany().HasForeignKey("DefaultIanaTimeZoneId").HasPrincipalKey(nameof(CatalogTimeZone.IanaTimeZoneId)).HasConstraintName($"fk_{table}_time_zone").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SupportedLanguage>().WithMany().HasForeignKey("DefaultLanguageCode").HasPrincipalKey(nameof(SupportedLanguage.LanguageCode)).HasConstraintName($"fk_{table}_language").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<DateFormatPreset>().WithMany().HasForeignKey("DefaultDateFormatPresetKey").HasPrincipalKey(nameof(DateFormatPreset.DateFormatPresetKey)).HasConstraintName($"fk_{table}_date_format").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<NumberFormatPreset>().WithMany().HasForeignKey("DefaultNumberFormatPresetKey").HasPrincipalKey(nameof(NumberFormatPreset.NumberFormatPresetKey)).HasConstraintName($"fk_{table}_number_format").OnDelete(DeleteBehavior.Restrict);
    }
}
