using System.Text.RegularExpressions;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EnterpriseForms.ArchitectureTests;

/// <summary>
/// Phase C17 (OD-AI-15/16) fitness functions for the migration import tables: mapped names; schema-owned guards like C13's (forward-only state
/// machine equal to <see cref="MigrationImportJobStates.Transitions"/>, immutable identity and verified package binding, committed parts final,
/// insert-only provenance); and no DELETE for the runtime role.
/// </summary>
public sealed class C17MigrationImportSchemaTests
{
    private static readonly Microsoft.EntityFrameworkCore.Metadata.IModel Model = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>(new BusinessDesignTimeFactory().CreateDbContext([])).Model;

    private static string Migration() => File.ReadAllText(Directory.GetFiles(RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "Migrations"), "*_BusinessC17MigrationImports.cs").Single());

    [Fact]
    public void TheMigrationImportTablesAreMappedWithTheirNames()
    {
        Assert.Equal("migration_import_jobs", Model.FindEntityType(typeof(MigrationImportJob))!.GetTableName());
        Assert.Equal("migration_import_job_parts", Model.FindEntityType(typeof(MigrationImportJobPart))!.GetTableName());
        Assert.Equal("imported_record_revisions", Model.FindEntityType(typeof(ImportedRecordRevision))!.GetTableName());
    }

    [Fact]
    public void TheGuardsKeepTheStateMachineForwardOnlyAndTheProvenanceInsertOnly()
    {
        var migration = Migration();
        foreach (var trigger in new[] { "trg_migration_import_jobs_guard BEFORE UPDATE ON migration_import_jobs", "trg_migration_import_job_parts_guard BEFORE UPDATE ON migration_import_job_parts", "trg_imported_record_revisions_guard BEFORE UPDATE ON imported_record_revisions" })
        {
            Assert.Contains("CREATE TRIGGER " + trigger, migration, StringComparison.Ordinal);
        }

        var jobs = Regex.Match(migration, @"CREATE FUNCTION public\.migration_import_jobs_guard\(\).*?\$guard\$;", RegexOptions.Singleline).Value;
        var pairs = Regex.Matches(Regex.Match(jobs, @"NOT IN \((.*?)\) THEN", RegexOptions.Singleline).Groups[1].Value, @"\('(\w+)','(\w+)'\)").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToHashSet();
        Assert.True(pairs.SetEquals(MigrationImportJobStates.Transitions), "the guard's transitions differ from MigrationImportJobStates.Transitions");
        Assert.Contains("MIGRATION_IMPORT_JOB_IDENTITY_IMMUTABLE", jobs, StringComparison.Ordinal);
        Assert.Contains("MIGRATION_IMPORT_JOB_PACKAGE_IMMUTABLE", jobs, StringComparison.Ordinal);
        Assert.Contains("MIGRATION_IMPORT_JOB_TERMINAL", jobs, StringComparison.Ordinal);
        Assert.Contains("IMPORTED_RECORD_REVISION_INSERT_ONLY", migration, StringComparison.Ordinal);
        Assert.Contains("migrationBuilder.Sql(GuardSql);", migration, StringComparison.Ordinal);
        Assert.Contains("migrationBuilder.Sql(DropGuardSql);", migration, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRuntimeRoleDeletesNothingAndNeverUpdatesProvenance()
    {
        var grants = File.ReadAllText(RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "BusinessRuntimeGrants.cs"));
        // No statement grants DELETE (the insert-only list is SELECT, INSERT; the column-level UPDATE grants never name the provenance table).
        Assert.DoesNotMatch(@"GRANT[^""]*DELETE", grants);
        Assert.DoesNotContain("[\"imported_record_revisions\"]", grants, StringComparison.Ordinal);
        Assert.Contains("\"migration_import_jobs\", \"migration_import_job_parts\", \"imported_record_revisions\"", grants, StringComparison.Ordinal);
    }
}
