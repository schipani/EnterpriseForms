using EnterpriseForms.Infrastructure.Persistence;
using EnterpriseForms.Infrastructure.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EnterpriseForms.ArchitectureTests;

/// <summary>Acceptance test 28: schema-level rejection of single-word and misnamed columns.</summary>
public sealed class DatabaseNamingTests
{
    [Theory]
    [InlineData("name")]
    [InlineData("email")]
    [InlineData("value")]
    [InlineData("status")]
    [InlineData("type")]
    [InlineData("label")]
    [InlineData("description")]
    [InlineData("revision")]
    [InlineData("action")]
    [InlineData("reason")]
    [InlineData("title")]
    [InlineData("key")]
    public void SingleWordColumnsAreRejected(string column)
    {
        var violation = DatabaseColumnNamingRules.EvaluateColumn("form_records", column, isPrimaryOrForeignKey: false);
        Assert.NotNull(violation);
    }

    [Theory]
    [InlineData("email_address")]
    [InlineData("team_name")]
    [InlineData("string_value")]
    [InlineData("record_status")]
    [InlineData("draft_revision")]
    [InlineData("audit_action")]
    [InlineData("row_signature_key_version")]
    public void DescriptiveMultiwordColumnsAreAccepted(string column)
    {
        Assert.Null(DatabaseColumnNamingRules.EvaluateColumn("form_records", column, isPrimaryOrForeignKey: false));
    }

    [Theory]
    [InlineData("FormRecordId")]
    [InlineData("form-record-id")]
    [InlineData("Form_Record")]
    [InlineData("\"name\"")]
    public void NonSnakeCaseIsRejected(string column)
    {
        var violation = DatabaseColumnNamingRules.EvaluateColumn("form_records", column, isPrimaryOrForeignKey: false);
        Assert.Equal("NAME-SNAKE", violation?.RuleCode);
    }

    [Theory]
    [InlineData("form_definitions", "form_definition_id")]
    [InlineData("field_string_values", "field_string_value_id")]
    [InlineData("record_access_challenges", "record_access_challenge_id")]
    [InlineData("countries", "country_id")]
    [InlineData("audit_event_outbox", "audit_event_outbox_id")]
    [InlineData("organization_catalog_option_policies", "organization_catalog_option_policy_id")]
    [InlineData("form_definition_translations", "form_definition_translation_id")]
    [InlineData("geographic_regions", "geographic_region_id")]
    [InlineData("administrative_divisions", "administrative_division_id")]
    [InlineData("time_zone_catalog", "time_zone_catalog_id")]
    [InlineData("time_zone_geographic_mappings", "time_zone_geographic_mapping_id")]
    [InlineData("option_geographic_affinities", "option_geographic_affinity_id")]
    [InlineData("list_option_dependencies", "list_option_dependency_id")]
    [InlineData("reference_catalog_names", "reference_catalog_name_id")]
    [InlineData("organization_setting_candidates", "organization_setting_candidate_id")]
    [InlineData("organization_catalog_changes", "organization_catalog_change_id")]
    public void PrimaryKeyFollowsSingularEntityNamePlusId(string table, string pk)
    {
        Assert.Null(DatabaseColumnNamingRules.EvaluatePrimaryKey(table, pk));
    }

    [Theory]
    [InlineData("form_records", "id")]
    [InlineData("form_records", "record_id")]
    [InlineData("field_definitions", "field_id")]
    public void ShortenedPrimaryKeysAreRejected(string table, string pk)
    {
        Assert.NotNull(DatabaseColumnNamingRules.EvaluatePrimaryKey(table, pk));
    }

    [Fact]
    public void KeyColumnsRequireIdSuffix()
    {
        Assert.Null(DatabaseColumnNamingRules.EvaluateColumn("form_records", "owner_user_id", isPrimaryOrForeignKey: true));
        Assert.NotNull(DatabaseColumnNamingRules.EvaluateColumn("form_records", "owner_user", isPrimaryOrForeignKey: true));
        Assert.NotNull(DatabaseColumnNamingRules.EvaluateColumn("form_records", "id", isPrimaryOrForeignKey: true));
    }

    /// <summary>Phase C14 (AC-C14-22): the form-name translation table and the two new form_definitions columns are mapped with descriptive multiword names and a table-derived primary key.</summary>
    [Fact]
    public void FormNameTranslationSchemaFollowsTheNamingRules()
    {
        var options = new DbContextOptionsBuilder<BusinessDbContext>()
            .UseNpgsql("Host=model-only.invalid;Database=unused;Username=unused;Password=unused")
            .Options;
        using var context = new BusinessDbContext(options);
        var translations = context.Model.GetEntityTypes().Single(e => e.GetTableName() == "form_definition_translations");
        var columns = translations.GetProperties().Select(p => p.GetColumnName()).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
            ["created_by_user_id", "created_on", "form_definition_id", "form_definition_translation_id", "language_code", "modified_by_user_id", "modified_on", "tenant_id",
                "translated_form_definition_description", "translated_form_definition_name", "translation_removed_by_user_id", "translation_removed_on", "translation_source_digest"],
            columns);
        Assert.Equal("form_definition_translation_id", translations.FindPrimaryKey()!.Properties.Single().GetColumnName());
        Assert.All(columns, c => Assert.Null(DatabaseColumnNamingRules.EvaluateColumn("form_definition_translations", c, isPrimaryOrForeignKey: c.EndsWith("_id", StringComparison.Ordinal))));
        var definitions = context.Model.GetEntityTypes().Single(e => e.GetTableName() == "form_definitions").GetProperties().Select(p => p.GetColumnName()).ToList();
        Assert.Contains("name_source_language_code", definitions);
        Assert.Contains("name_translations_revision", definitions);
    }

    [Fact]
    public void CompiledBusinessModelHasNoNamingViolations()
    {
        var options = new DbContextOptionsBuilder<BusinessDbContext>()
            .UseNpgsql("Host=model-only.invalid;Database=unused;Username=unused;Password=unused")
            .Options;
        using var context = new BusinessDbContext(options);
        var violations = ModelNamingValidator.Validate(context.Model);
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations.Select(v => $"{v.ObjectName}: {v.RuleCode} ({v.Detail})")));
    }
}
