using System.Text.RegularExpressions;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EnterpriseForms.ArchitectureTests;

/// <summary>
/// Phase C12 WP2/WP3 fitness functions (WP-0 §3.11, §5; G08; AC-C12-07):
/// <list type="bullet">
/// <item>the export tables hold identifiers, counts, codes and digests only — no value, label or file-name column;</item>
/// <item>the state and kind CHECKs equal the server constants;</item>
/// <item>the runtime role inserts and updates only the listed state columns and deletes nothing;</item>
/// <item>notifications of the export kinds carry exactly one target, the export job;</item>
/// <item>the Exports feature never reaches SpiceDB, the Authority store or the search seal, and never stores plaintext artifacts on disk.</item>
/// </list>
/// </summary>
public sealed class C12ExportSchemaTests
{
    private static readonly Microsoft.EntityFrameworkCore.Metadata.IModel Model = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>(new BusinessDesignTimeFactory().CreateDbContext([])).Model;

    private static IEnumerable<string> QuotedCodes(string text) => Regex.Matches(text, "'([A-Za-z]+)'").Select(m => m.Groups[1].Value);

    [Fact]
    public void ExportTablesHoldNoValueLabelOrFileNameColumn()
    {
        var job = Model.FindEntityType(typeof(ExportJob))!;
        Assert.Equal(
            ["export_format_name", "export_intent_name", "export_job_state", "export_scope_kind_name", "idempotency_key_text", "invalidation_reason_code", "job_lease_owner_text", "last_error_code",
                "manifest_sha256_hex", "presentation_iana_time_zone_id", "record_set_digest_hex", "request_digest_hex", "requested_form_record_ids", "scope_digest_hex", "selected_field_definition_ids",
                // BL-DOCSEC-01 DS-2a: the withheld-document hint holds identifiers and the reason code only (never a file name).
                "withheld_documents_json"],
            job.GetProperties().Where(p => p.ClrType == typeof(string)).Select(p => p.GetColumnName()).Order(StringComparer.Ordinal).ToList());
        var part = Model.FindEntityType(typeof(ExportJobPart))!;
        Assert.Equal(["ciphertext_sha256_hex", "encryption_key_reference", "part_content_kind_name", "plaintext_sha256_hex", "storage_object_key"],
            part.GetProperties().Where(p => p.ClrType == typeof(string)).Select(p => p.GetColumnName()).Order(StringComparer.Ordinal).ToList());
        Assert.DoesNotContain(Model.FindEntityType(typeof(ExportJobRecord))!.GetProperties(), p => p.ClrType == typeof(string));
        foreach (var entity in new[] { job, part })
        {
            Assert.All(entity.GetProperties().Where(p => p.ClrType == typeof(string) && p.GetColumnType() != "jsonb"), p => Assert.NotNull(p.GetMaxLength()));
        }
    }

    [Fact]
    public void StateKindAndNotificationChecksEqualTheServerConstants()
    {
        var job = Model.FindEntityType(typeof(ExportJob))!;
        Assert.Equal(ExportJobStates.All, QuotedCodes(job.GetCheckConstraints().Single(c => c.Name == "ck_export_jobs_state").Sql).ToList());
        var part = Model.FindEntityType(typeof(ExportJobPart))!;
        Assert.Equal(ExportPartKinds.All, QuotedCodes(part.GetCheckConstraints().Single(c => c.Name == "ck_export_job_parts_kind").Sql).ToList());
        var notification = Model.FindEntityType(typeof(UserNotification))!;
        Assert.Contains("target_export_job_id", notification.GetCheckConstraints().Single(c => c.Name == "ck_user_notifications_single_target").Sql, StringComparison.Ordinal);
        Assert.Equal(["ExportReady", "ExportInvalidated"], QuotedCodes(notification.GetCheckConstraints().Single(c => c.Name == "ck_user_notifications_export_target").Sql).ToList());
        Assert.Contains(notification.GetIndexes(), i => i.GetDatabaseName() == "uq_user_notifications_export" && i.IsUnique);
        Assert.Contains(part.GetIndexes(), i => i.GetDatabaseName() == "uq_export_job_parts_committed" && i.IsUnique && i.GetFilter() == "part_committed_on IS NOT NULL");
        Assert.Contains(job.GetIndexes(), i => i.GetDatabaseName() == "uq_export_jobs_idempotency" && i.IsUnique);
    }

    [Fact]
    public void TheRuntimeRoleUpdatesOnlyStateColumnsOfTheExportTablesAndDeletesNothing()
    {
        var source = File.ReadAllText(RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "BusinessRuntimeGrants.cs"));
        Assert.Contains("\"export_jobs\", \"export_job_records\", \"export_job_parts\",", source, StringComparison.Ordinal);
        Assert.Contains("[\"export_job_records\"] = [\"export_job_part_id\"]", source, StringComparison.Ordinal);
        Assert.Contains("[\"export_job_parts\"] = [\"wrapped_data_key_bytes\", \"part_committed_on\", \"part_purged_on\"]", source, StringComparison.Ordinal);
        var jobGrant = Regex.Match(source, @"\[""export_jobs""\] =\s*\[(?<columns>[^\]]*)\]", RegexOptions.Singleline);
        Assert.True(jobGrant.Success);
        var columns = Regex.Matches(jobGrant.Groups["columns"].Value, "\"([a-z0-9_]+)\"").Select(m => m.Groups[1].Value).ToList();
        foreach (var immutable in new[] { "export_job_id", "tenant_id", "requested_by_user_id", "idempotency_key_text", "request_digest_hex", "export_format_name", "export_intent_name", "created_on", "selected_field_definition_ids", "requested_form_record_ids" })
        {
            Assert.DoesNotContain(immutable, columns);
        }

        Assert.DoesNotMatch(@"GRANT[^\n""]*DELETE", source);
    }

    /// <summary>
    /// C12 review finding 14: the job guard makes the expiry hints immutable once set (NULL → value only), so a runtime write cannot
    /// extend the generation deadline, the scope expiry or the artifact expiry (the Authority's own instants still bound every decision).
    /// </summary>
    [Fact]
    public void TheJobGuardMakesTheExpiryHintsImmutableOnceSet()
    {
        var migration = File.ReadAllText(RepositoryPaths.Combine("src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "Migrations", "20261129040000_BusinessC12ExportJobs.cs"));
        var guard = Regex.Match(migration, @"CREATE FUNCTION public\.export_jobs_guard\(\).*?\$guard\$;", RegexOptions.Singleline).Value;
        Assert.NotEmpty(guard);
        var clause = Regex.Match(guard, @"IF (?<condition>[^;]*?) THEN\s*RAISE EXCEPTION 'EXPORT_JOB_EXPIRY_IMMUTABLE'", RegexOptions.Singleline);
        Assert.True(clause.Success, "the guard raises EXPORT_JOB_EXPIRY_IMMUTABLE");
        var condition = Regex.Replace(clause.Groups["condition"].Value, @"\s+", " ");
        foreach (var column in new[] { "generation_deadline_on", "scope_expires_on", "expires_on" })
        {
            Assert.Contains($"OLD.{column} IS NOT NULL AND NEW.{column} IS DISTINCT FROM OLD.{column}", condition, StringComparison.Ordinal);
        }

        // The guard runs before the same-state shortcut, so it applies to every update (Ready rows included).
        Assert.True(guard.IndexOf("EXPORT_JOB_EXPIRY_IMMUTABLE", StringComparison.Ordinal) < guard.IndexOf("IF NEW.export_job_state = OLD.export_job_state", StringComparison.Ordinal));
    }

    [Fact]
    public void TheExportsFeatureReachesNoAuthorityInternalsNoSearchSealAndNoDisk()
    {
        var root = RepositoryPaths.Combine("src", "backend");
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(p => p.Contains(Path.DirectorySeparatorChar + "Exports" + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !p.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            // Code only: documentation comments may name the Authority and its permission.
            var text = string.Join('\n', File.ReadLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            text = Regex.Replace(text, @"\.WithSummary\(""[^""]*""\)", string.Empty);
            Assert.DoesNotContain("SpiceDb", text, StringComparison.Ordinal);
            Assert.DoesNotContain("using AuthorizationAuthority", text, StringComparison.Ordinal);
            Assert.DoesNotContain("SearchSealVerifier", text, StringComparison.Ordinal);
            Assert.DoesNotContain("File.WriteAll", text, StringComparison.Ordinal);
            Assert.DoesNotContain("FileStream", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Path.GetTempFileName", text, StringComparison.Ordinal);
            Assert.DoesNotContain("export_records", text, StringComparison.Ordinal);
        }
    }
}
