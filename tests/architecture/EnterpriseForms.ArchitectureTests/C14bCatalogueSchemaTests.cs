using System.Text.RegularExpressions;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.Infrastructure.Persistence;
using EnterpriseForms.Infrastructure.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace EnterpriseForms.ArchitectureTests;

/// <summary>
/// Phase C14b WP-A2 fitness functions (WP-0 §3.1–§3.3, §3.7, §5; delta review M5, M7, m8, m9, m12):
/// <list type="bullet">
/// <item>the catalogue tables are mapped with descriptive multiword columns, entity-named primary keys and bounded text columns;</item>
/// <item>the CHECK constraints equal the domain constants (catalogue types, typed references, row-version, change and candidate states);</item>
/// <item>the seeded rows of the model equal <see cref="ReferenceCatalogSeed"/>, and existing organizations receive no policy rows;</item>
/// <item>the runtime role only reads the reference tables, writes the headed tables by insert plus exactly the guarded state columns, and deletes nothing;</item>
/// <item>the single C14b migration creates the schema-owned guards in Up and drops them in Down.</item>
/// </list>
/// </summary>
public sealed class C14bCatalogueSchemaTests
{
    private static readonly string MigrationId = Path.GetFileNameWithoutExtension(Directory.GetFiles(
        RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "Migrations"), "*_BusinessC14bOrganizationCatalogues.cs").Single());

    private static readonly IModel Model = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<IDesignTimeModel>(new BusinessDesignTimeFactory().CreateDbContext([])).Model;

    private static readonly string[] ReferenceTables =
    [
        "geographic_regions", "countries", "administrative_divisions", "reference_catalog_names", "supported_languages", "time_zone_catalog",
        "time_zone_geographic_mappings", "date_format_presets", "number_format_presets",
    ];

    private static readonly string[] HeadedRowVersionTables = ["organization_catalog_option_policies", "organization_list_configurations", "list_option_dependencies", "option_geographic_affinities"];

    private static readonly string[] RowVersionStateColumns = ["row_version_state_name", "retired_by_organization_catalog_change_id", "row_version_resolved_on"];

    private static IEntityType Table(string name) => Model.GetEntityTypes().Single(e => e.GetTableName() == name);

    private static string Check(string table, string name) => Table(table).GetCheckConstraints().Single(c => c.Name == name).Sql;

    private static IEnumerable<string> QuotedCodes(string text) => Regex.Matches(text, "'([A-Za-z_]+)'").Select(m => m.Groups[1].Value).Distinct();

    private static string Source(params string[] path) => File.ReadAllText(RepositoryPaths.Combine(path));

    [Fact]
    public void EveryCatalogueTableFollowsTheNamingRulesAndBoundsItsText()
    {
        foreach (var table in ReferenceTables.Concat(HeadedRowVersionTables).Concat(["organization_catalog_changes", "organization_setting_candidates"]))
        {
            var entity = Table(table);
            Assert.Equal(DatabaseColumnNamingRules.Singularize(table) + "_id", entity.FindPrimaryKey()!.Properties.Single().GetColumnName());
            foreach (var property in entity.GetProperties())
            {
                var column = property.GetColumnName();
                Assert.Null(DatabaseColumnNamingRules.EvaluateColumn(table, column, isPrimaryOrForeignKey: column.EndsWith("_id", StringComparison.Ordinal)));
                if (property.ClrType == typeof(string) && property.GetColumnType() != "jsonb")
                {
                    Assert.True(property.GetMaxLength() is not null, $"{table}.{column} needs a maximum length");
                }
            }
        }

        // Delta review m8/m9: the top-level geography order and the tzdb source of each zone mapping are persisted.
        Assert.NotNull(Table("countries").FindProperty(nameof(Country.TopLevelChoiceSortOrder)));
        Assert.NotNull(Table("geographic_regions").FindProperty(nameof(GeographicRegion.TopLevelChoiceSortOrder)));
        Assert.Equal("mapping_source_name", Table("time_zone_geographic_mappings").FindProperty(nameof(TimeZoneGeographicMapping.MappingSourceName))!.GetColumnName());
        Assert.Equal("default_region_id", Table("organization_settings").FindProperty(nameof(OrganizationSetting.DefaultRegionId))!.GetColumnName());
        Assert.True(Table("option_lists").FindProperty(nameof(OptionList.TenantId))!.IsNullable);
    }

    [Fact]
    public void TheChecksEqualTheDomainConstants()
    {
        Assert.Equal(CatalogTypedReferences.CheckConstraintSql(CatalogTypeKeys.All), Check("organization_catalog_option_policies", "ck_organization_catalog_option_policies_reference"));
        Assert.Equal(CatalogTypedReferences.CheckConstraintSql(CatalogTypeKeys.AffinityEntries), Check("option_geographic_affinities", "ck_option_geographic_affinities_reference"));
        Assert.Equal(CatalogTypedReferences.CheckConstraintSql(CatalogTypeKeys.Named), Check("reference_catalog_names", "ck_reference_catalog_names_reference"));
        Assert.Contains("'FIELD_OPTION'", Check("organization_catalog_option_policies", "ck_organization_catalog_option_policies_reference"), StringComparison.Ordinal);
        Assert.Null(Table("reference_catalog_names").FindProperty(nameof(ReferenceCatalogName.FieldOptionId)));
        Assert.Null(Table("option_geographic_affinities").FindProperty(nameof(OptionGeographicAffinity.FieldOptionId)));
        foreach (var table in HeadedRowVersionTables)
        {
            Assert.Equal(CatalogRowVersionStates.All, QuotedCodes(Check(table, $"ck_{table}_state")).ToList());
        }

        Assert.Equal(CatalogChangeStates.All, QuotedCodes(Check("organization_catalog_changes", "ck_organization_catalog_changes_state")).ToList());
        Assert.Equal(CatalogChangeKinds.All, QuotedCodes(Check("organization_catalog_changes", "ck_organization_catalog_changes_kind")).ToList());
        Assert.Equal(OrganizationSettingCandidateStates.All, QuotedCodes(Check("organization_setting_candidates", "ck_organization_setting_candidates_state")).ToList());
        Assert.Equal(TimeZoneMappingSources.All, Regex.Matches(Check("time_zone_geographic_mappings", "ck_time_zone_geographic_mappings_source"), "'([^']+)'").Select(m => m.Groups[1].Value).ToList());
        Assert.Contains("parent_option_list_item_id <> child_option_list_item_id", Check("list_option_dependencies", "ck_list_option_dependencies_not_self"), StringComparison.Ordinal);
        Assert.Contains("(list_scope_name = 'Global') = (tenant_id IS NULL)", Check("option_lists", "ck_option_lists_scope"), StringComparison.Ordinal);

        // One Effective and one Staged version per natural key; NULL reference columns compare equal.
        foreach (var table in HeadedRowVersionTables)
        {
            var indexes = Table(table).GetIndexes().Where(i => i.IsUnique).ToList();
            Assert.Contains(indexes, i => i.GetFilter() == "row_version_state_name = 'Effective'");
            Assert.Contains(indexes, i => i.GetFilter() == "row_version_state_name = 'Staged'");
        }

        Assert.All(Table("organization_catalog_option_policies").GetIndexes().Where(i => i.IsUnique), i => Assert.False(i.GetAreNullsDistinct() ?? true));
    }

    [Fact]
    public void TheModelSeedsExactlyTheReferenceCatalogueAndNoOrganizationPolicy()
    {
        int Seeded(string table) => Table(table).GetSeedData().Count();
        Assert.Equal(ReferenceCatalogSeed.GeographicRegions.Count, Seeded("geographic_regions"));
        Assert.Equal(ReferenceCatalogSeed.Countries.Count, Seeded("countries"));
        Assert.Equal(ReferenceCatalogSeed.AdministrativeDivisions.Count, Seeded("administrative_divisions"));
        Assert.Equal(ReferenceCatalogSeed.SupportedLanguages.Count, Seeded("supported_languages"));
        Assert.Equal(ReferenceCatalogSeed.TimeZones.Count, Seeded("time_zone_catalog"));
        Assert.Equal(ReferenceCatalogSeed.TimeZoneGeographicMappings.Count, Seeded("time_zone_geographic_mappings"));
        Assert.Equal(ReferenceCatalogSeed.DateFormatPresets.Count, Seeded("date_format_presets"));
        Assert.Equal(ReferenceCatalogSeed.NumberFormatPresets.Count, Seeded("number_format_presets"));
        Assert.Equal(ReferenceCatalogSeed.Names.Count, Seeded("reference_catalog_names"));
        Assert.Equal(ReferenceCatalogSeed.GlobalAffinities.Count, Seeded("option_geographic_affinities"));
        Assert.Equal(ReferenceCatalogSeed.GlobalLists.Count, Seeded("option_lists"));
        Assert.Equal(ReferenceCatalogSeed.GlobalListItems.Count, Seeded("option_list_items"));
        Assert.Equal(ReferenceCatalogSeed.GlobalDependencies.Count, Seeded("list_option_dependencies"));
        foreach (var table in new[] { "organization_catalog_option_policies", "organization_list_configurations", "organization_catalog_changes", "organization_setting_candidates", "organization_settings" })
        {
            Assert.Equal(0, Seeded(table)); // absent row = enabled; existing organizations start with everything enabled
        }
    }

    [Fact]
    public void TheRuntimeRoleReadsReferenceTablesAndOnlyAdvancesStateColumnsOfHeadedRows()
    {
        var source = Source("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "BusinessRuntimeGrants.cs");
        string[] List(string name) => [.. Regex.Matches(Regex.Match(source, name + @" =\s*\[(?<tables>[^\]]*)\]", RegexOptions.Singleline).Groups["tables"].Value, "\"([a-z0-9_]+)\"").Select(m => m.Groups[1].Value)];
        var readOnly = List("ReadOnlyTables");
        var insertOnly = List("InsertOnlyTables");
        var projection = List("ProjectionTables");
        Assert.Equal(ReferenceTables.Order(StringComparer.Ordinal), readOnly.Order(StringComparer.Ordinal));
        Assert.Empty(readOnly.Intersect(insertOnly.Concat(projection)));
        Assert.Contains("GRANT SELECT ON public.{t} TO {runtimeRole}", source, StringComparison.Ordinal);

        Dictionary<string, string[]> expected = new(StringComparer.Ordinal)
        {
            ["organization_catalog_changes"] = ["change_state_name", "authority_security_command_id", "change_resolved_on", "change_resolved_by_user_id"],
            ["organization_setting_candidates"] = ["candidate_state_name", "candidate_resolved_on"],
        };
        foreach (var table in HeadedRowVersionTables)
        {
            expected[table] = RowVersionStateColumns;
        }

        var migration = Source("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "Migrations", MigrationId + ".cs");
        foreach (var (table, columns) in expected)
        {
            Assert.Contains(table, insertOnly);
            Assert.DoesNotContain(table, projection);
            var grant = Regex.Match(source, @"\[""" + table + @"""\] =\s*\[(?<columns>[^\]]*)\]", RegexOptions.Singleline);
            Assert.True(grant.Success, table);
            var granted = Regex.Matches(grant.Groups["columns"].Value, "\"([a-z0-9_]+)\"").Select(m => m.Groups[1].Value).ToList();
            Assert.Equal(columns.Order(StringComparer.Ordinal), granted.Order(StringComparer.Ordinal));
            var all = Table(table).GetProperties().Select(p => p.GetColumnName()).ToHashSet(StringComparer.Ordinal);
            Assert.All(granted, c => Assert.Contains(c, all));

            // The schema guard's mutable column list equals the column grant.
            var mutable = string.Join(", ", columns.Select(c => $"'{c}'"));
            Assert.Contains($"mutable_columns text[] := ARRAY[{mutable}]", migration, StringComparison.Ordinal);
        }

        Assert.DoesNotMatch(@"GRANT[^\n""]*DELETE", source);
    }

    [Fact]
    public void TheMigrationCreatesTheGuardsInUpAndDropsThemInDown()
    {
        var migration = Source("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "Migrations", MigrationId + ".cs");
        var up = migration[migration.IndexOf("protected override void Up", StringComparison.Ordinal)..migration.IndexOf("protected override void Down", StringComparison.Ordinal)];
        var down = migration[migration.IndexOf("protected override void Down", StringComparison.Ordinal)..];
        Assert.Contains("migrationBuilder.Sql(GuardSql);", up, StringComparison.Ordinal);
        Assert.Contains("migrationBuilder.Sql(DropGuardSql);", down, StringComparison.Ordinal);
        foreach (var table in HeadedRowVersionTables)
        {
            Assert.Contains($"CREATE TRIGGER trg_{table}_guard BEFORE UPDATE ON {table}", migration, StringComparison.Ordinal);
            Assert.Contains($"DROP TRIGGER IF EXISTS trg_{table}_guard ON {table};", migration, StringComparison.Ordinal);
        }

        foreach (var function in new[] { "organization_catalog_row_version_guard", "organization_catalog_changes_guard", "organization_setting_candidates_guard", "list_option_dependencies_scope_guard" })
        {
            Assert.Contains($"CREATE FUNCTION public.{function}() RETURNS trigger", migration, StringComparison.Ordinal);
            Assert.Contains($"LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$", migration, StringComparison.Ordinal);
            Assert.Contains($"REVOKE ALL ON FUNCTION public.{function}() FROM PUBLIC;", migration, StringComparison.Ordinal);
            Assert.Contains($"DROP FUNCTION IF EXISTS public.{function}();", migration, StringComparison.Ordinal);
        }

        // Exactly one migration creates the catalogue tables (one migration owner per new table).
        var migrations = Directory.GetFiles(RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "Migrations"), "*.cs")
            .Where(f => !f.EndsWith(".Designer.cs", StringComparison.Ordinal) && !f.EndsWith("ModelSnapshot.cs", StringComparison.Ordinal)).ToList();
        foreach (var table in ReferenceTables.Concat(HeadedRowVersionTables).Concat(["organization_catalog_changes", "organization_setting_candidates"]))
        {
            Assert.Single(migrations, f => File.ReadAllText(f).Contains($"name: \"{table}\",\n                columns:", StringComparison.Ordinal)
                || File.ReadAllText(f).Contains($"name: \"{table}\",\r\n                columns:", StringComparison.Ordinal));
        }
    }
}
