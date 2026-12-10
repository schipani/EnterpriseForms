using System.Diagnostics;
using System.Text.Json;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Domain.Features.Retention;
using AuthorizationAuthority.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D review M3 on a disposable PostgreSQL 18 with the real Authority migrations (started by
/// <c>scripts/dev/sec-bl-01-wp4-pg-azurite-gate.ps1</c>): the organization-lock hold of a governance publication's retained-version
/// inventory, measured through the runtime store on a realistic synthetic dataset. Scenario A is a full governance publication at the
/// record limit (2,000 records, 25 accepted revisions each, two attachments and eight field values per commit); scenario B is one record
/// at the per-record history bound (10,000 revisions, three attachments and five field values per commit). Each inventory is the real
/// <see cref="RetainedVersionInventory.ComputeAsync"/> (strict, default budget) inside the runtime scope that holds the organization lock.
/// The synthetic manifest rows are bulk inserted by the administrative (superuser) connection with
/// <c>session_replication_role = replica</c> (no content-change operation rows exist for them; check constraints still apply). Synthetic
/// data only; Development/Testing evidence; the numbers are printed and written to the evidence directory when one is given.
/// </summary>
public sealed partial class JournalVerificationPostgresIntegrationTests
{
    private sealed record MeasuredHead(Guid FormRecordId, Guid CommittedOperationId, long ContentRevision, Dictionary<Guid, int?> Attachments);

    /// <summary>Inserts <paramref name="records"/> records of <paramref name="revisions"/> commits each, <paramref name="attachments"/> attachment leaves and <paramref name="fields"/> field leaves per commit.</summary>
    private static async Task<List<MeasuredHead>> SeedInventoryDatasetAsync(Guid org, int records, int revisions, int attachments, int fields)
    {
        await using var connection = new NpgsqlConnection(Admin);
        await connection.OpenAsync(Ct);
        async Task RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 600 };
            command.Parameters.AddWithValue("org", org);
            command.Parameters.AddWithValue("records", records);
            command.Parameters.AddWithValue("revisions", revisions);
            command.Parameters.AddWithValue("attachments", attachments);
            command.Parameters.AddWithValue("leaves", attachments + fields);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await RunAsync("SET session_replication_role = replica");
        await RunAsync("DROP TABLE IF EXISTS measured_commits");
        await RunAsync("CREATE TEMP TABLE measured_commits AS SELECT gen_random_uuid() AS record_manifest_commit_id, r.form_record_id, g::bigint AS committed_content_revision, "
            + "gen_random_uuid() AS committed_operation_id FROM (SELECT gen_random_uuid() AS form_record_id FROM generate_series(1, @records)) r, generate_series(1, @revisions) g");
        await RunAsync("INSERT INTO authority.record_manifest_commits (record_manifest_commit_id, organization_id, form_record_id, committed_operation_id, committed_content_revision, "
            + "manifest_schema_version, manifest_algorithm_version, row_signature_key_version, manifest_leaf_count, manifest_root_digest, manifest_leaf_index_digest, manifest_committed_on) "
            + "SELECT record_manifest_commit_id, @org, form_record_id, committed_operation_id, committed_content_revision, 1, 1, 1, @leaves, decode(repeat('aa', 32), 'hex'), "
            + "decode(repeat('bb', 32), 'hex'), now() FROM measured_commits");
        // Attachment k of a record carries version 1 + (revision - 1) / (k + 1): attachment 0 is replaced at every revision, attachment 1 at every second one, and so on.
        await RunAsync("INSERT INTO authority.record_manifest_leaves (record_manifest_leaf_id, record_manifest_commit_id, manifest_leaf_position, manifest_item_key, manifest_item_kind_code, "
            + "manifest_item_id, canonical_payload_digest, row_signature, manifest_leaf_digest, attachment_version_number) "
            + "SELECT gen_random_uuid(), c.record_manifest_commit_id, k, decode(lpad(to_hex(k), 34, '0'), 'hex'), CASE WHEN k < @attachments THEN 5 ELSE 3 END, "
            + "CASE WHEN k < @attachments THEN md5(c.form_record_id::text || ':' || k)::uuid ELSE gen_random_uuid() END, decode(repeat('01', 32), 'hex'), decode(repeat('02', 32), 'hex'), "
            + "decode(repeat('03', 32), 'hex'), CASE WHEN k < @attachments THEN (1 + (c.committed_content_revision - 1) / (k + 1))::int ELSE NULL END "
            + "FROM measured_commits c, generate_series(0, @leaves - 1) k");
        await RunAsync("SET session_replication_role = origin");
        // VACUUM (not only ANALYZE) sets the visibility map, as autovacuum does on a settled table, so the planner can choose index-only scans.
        await RunAsync("VACUUM ANALYZE authority.record_manifest_commits");
        await RunAsync("VACUUM ANALYZE authority.record_manifest_leaves");

        var heads = new Dictionary<Guid, MeasuredHead>();
        await using (var command = new NpgsqlCommand(
            "SELECT c.form_record_id, c.committed_operation_id, c.committed_content_revision, l.manifest_item_id, l.attachment_version_number FROM authority.record_manifest_commits c "
            + "JOIN authority.record_manifest_leaves l ON l.record_manifest_commit_id = c.record_manifest_commit_id AND l.manifest_item_kind_code = 5 "
            + "WHERE c.organization_id = @org AND c.committed_content_revision = @revisions", connection))
        {
            command.Parameters.AddWithValue("org", org);
            command.Parameters.AddWithValue("revisions", (long)revisions);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                var record = reader.GetGuid(0);
                if (!heads.TryGetValue(record, out var head))
                {
                    heads[record] = head = new MeasuredHead(record, reader.GetGuid(1), reader.GetInt64(2), []);
                }

                head.Attachments[reader.GetGuid(3)] = reader.GetInt32(4);
            }
        }

        Assert.Equal(records, heads.Count);
        return heads.Values.ToList();
    }

    /// <summary>
    /// Round-2 minor 7: EXPLAIN (ANALYZE, BUFFERS) of exactly the SQL EF Core generates for the store's query (its text from
    /// <c>ToQueryString</c>, executed through <c>CreateDbCommand</c> with the same bound parameters), never a hand-written copy.
    /// </summary>
    private static async Task<(string Sql, string Plan)> EfPlanAsync<T>(Func<AuthorityDbContext, IQueryable<T>> query)
    {
        await using var context = AdminContext();
        var queryable = query(context);
        var sql = queryable.ToQueryString();
        await context.Database.OpenConnectionAsync(Ct);
        await using var command = queryable.CreateDbCommand();
        command.CommandText = "EXPLAIN (ANALYZE, BUFFERS, COSTS OFF) " + command.CommandText;
        var lines = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                lines.Add(reader.GetString(0));
            }
        }

        return (sql, string.Join("\n", lines));
    }

    /// <summary>The plans of the inventory's two store queries for one record: the contiguity aggregate and the attachment-leaf read.</summary>
    private static async Task<Dictionary<string, object?>> InventoryPlansAsync(Guid org, Guid formRecordId, long revision)
    {
        var options = new ExportAuthorizationOptions();
        var (summarySql, summaryPlan) = await EfPlanAsync(c => AuthorityStore.ManifestRevisionSummaryQuery(c, org, formRecordId, revision));
        var (leavesSql, leavesPlan) = await EfPlanAsync(c => AuthorityStore.AttachmentLeavesUpToRevisionQuery(c, org, formRecordId, revision, options.MaximumRetainedVersionLeavesPerPublication + 1));

        // The contiguity aggregate is answered from the unique (organization, record, revision) index alone; the leaf read joins that index
        // to the partial attachment-leaf index.
        Assert.Contains("Index Only Scan using uq_manifest_record_revision", summaryPlan, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan", summaryPlan, StringComparison.Ordinal);
        Assert.Contains("uq_manifest_record_revision", leavesPlan, StringComparison.Ordinal);
        Assert.Contains("ix_manifest_leaf_attachment", leavesPlan, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan", leavesPlan, StringComparison.Ordinal);
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["revision_summary_sql"] = summarySql, ["revision_summary_plan"] = summaryPlan, ["attachment_leaves_sql"] = leavesSql, ["attachment_leaves_plan"] = leavesPlan,
        };
    }

    /// <summary>One publication's inventories under the organization lock; returns the lock hold and the per-record durations (ms).</summary>
    private static async Task<(double LockHoldMs, List<double> PerRecordMs, long Leaves, long Retained)> MeasureInventoriesAsync(Guid org, IReadOnlyList<MeasuredHead> heads)
    {
        var options = new ExportAuthorizationOptions();
        var budget = RetainedVersionBudget.From(options);
        var perRecord = new List<double>(heads.Count);
        long retained = 0;
        await using var scope = await RuntimeStore().BeginScopeAsync(Ct);
        var hold = Stopwatch.StartNew();
        Assert.NotNull(await scope.LockOrganizationAsync(org, Ct));
        foreach (var head in heads)
        {
            var started = Stopwatch.GetTimestamp();
            var result = await RetainedVersionInventory.ComputeAsync(scope, org, head.FormRecordId, head.CommittedOperationId, head.ContentRevision, head.Attachments, strict: true,
                options.MaximumRetainedVersionHistoryCommits, budget, Ct);
            perRecord.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            Assert.Null(result.Failure);
            retained += result.Retained.Count;
        }

        hold.Stop();
        return (hold.Elapsed.TotalMilliseconds, perRecord, budget.LeavesRead, retained);
    }

    /// <summary>
    /// Owner decision C-255 item 3: the lock hold of the locked re-validation that replaces the in-lock inventory: the organization lock and one
    /// grouped count of the accepted attachment-version dispositions of every record (the heads are re-read by the publication's existing
    /// bulk head check, which this synthetic dataset has no rows for). The inventories themselves run before the lock, in their own scope.
    /// </summary>
    private static async Task<(double LockHoldMs, double InventoriesOutsideLockMs)> MeasureLockedRevalidationAsync(Guid org, IReadOnlyList<MeasuredHead> heads)
    {
        var options = new ExportAuthorizationOptions();
        var outside = Stopwatch.StartNew();
        var counts = new Dictionary<Guid, int>();
        await using (var pre = await RuntimeStore().BeginScopeAsync(Ct))
        {
            counts = await pre.Retention.GetAttachmentDispositionCountsAsync(org, [.. heads.Select(h => h.FormRecordId)], Ct);
            var budget = RetainedVersionBudget.From(options);
            foreach (var head in heads)
            {
                Assert.Null((await RetainedVersionInventory.ComputeAsync(pre, org, head.FormRecordId, head.CommittedOperationId, head.ContentRevision, head.Attachments, strict: true,
                    options.MaximumRetainedVersionHistoryCommits, budget, Ct)).Failure);
            }
        }

        outside.Stop();
        await using var scope = await RuntimeStore().BeginScopeAsync(Ct);
        var hold = Stopwatch.StartNew();
        Assert.NotNull(await scope.LockOrganizationAsync(org, Ct));
        var now = await scope.Retention.GetAttachmentDispositionCountsAsync(org, [.. heads.Select(h => h.FormRecordId)], Ct);
        hold.Stop();
        Assert.Equal(counts.Count, now.Count);
        return (hold.Elapsed.TotalMilliseconds, outside.Elapsed.TotalMilliseconds);
    }

    private static double InventoryPercentile(List<double> values, double percentile)
    {
        var ordered = values.Order().ToList();
        return ordered[(int)Math.Min(ordered.Count - 1, Math.Ceiling(percentile * ordered.Count) - 1)];
    }

    [Fact]
    public async Task DocSecRetainedInventoryRefusesAGapInTheAcceptedHistoryOnPostgres()
    {
        // Round-2 minor 1 on the real store and schema: the contiguity aggregate sees a commit removed below the exported revision (its leaves
        // gone with it) and the inventory fails closed instead of returning a smaller set.
        Require();
        var org = await DocSecOrganizationAsync();
        var head = (await SeedInventoryDatasetAsync(org, records: 1, revisions: 6, attachments: 1, fields: 1)).Single();
        async Task<string?> ComputeAsync()
        {
            var options = new ExportAuthorizationOptions();
            await using var scope = await RuntimeStore().BeginScopeAsync(Ct);
            return (await RetainedVersionInventory.ComputeAsync(scope, org, head.FormRecordId, head.CommittedOperationId, head.ContentRevision, head.Attachments, strict: true,
                options.MaximumRetainedVersionHistoryCommits, RetainedVersionBudget.From(options), Ct)).Failure;
        }

        Assert.Null(await ComputeAsync());

        await using (var connection = new NpgsqlConnection(Admin))
        {
            await connection.OpenAsync(Ct);
            foreach (var sql in new[]
            {
                "SET session_replication_role = replica",
                "DELETE FROM authority.record_manifest_leaves WHERE record_manifest_commit_id = (SELECT record_manifest_commit_id FROM authority.record_manifest_commits WHERE organization_id = @org AND form_record_id = @record AND committed_content_revision = 3)",
                "DELETE FROM authority.record_manifest_commits WHERE organization_id = @org AND form_record_id = @record AND committed_content_revision = 3",
                "SET session_replication_role = origin",
            })
            {
                await using var command = new NpgsqlCommand(sql, connection);
                command.Parameters.AddWithValue("org", org);
                command.Parameters.AddWithValue("record", head.FormRecordId);
                await command.ExecuteNonQueryAsync(Ct);
            }
        }

        Assert.Equal(RetainedVersionReasons.Invalid, await ComputeAsync());
    }

    [Fact]
    public async Task DocSecAttachmentDispositionCountsAreGroupedPerRecordOnPostgres()
    {
        // Owner decision C-255 item 3: the locked re-validation counts the accepted attachment-version dispositions of every record in one
        // grouped query (the EF translation is proven here on the real store as the runtime role); other kinds and other records are not counted.
        Require();
        var org = await DocSecOrganizationAsync();
        var heads = await SeedInventoryDatasetAsync(org, records: 3, revisions: 4, attachments: 1, fields: 1);
        await using (var connection = new NpgsqlConnection(Admin))
        {
            await connection.OpenAsync(Ct);
            await using (var replica = new NpgsqlCommand("SET session_replication_role = replica", connection))
            {
                await replica.ExecuteNonQueryAsync(Ct);
            }

            async Task InsertAsync(Guid record, string kind, Guid? attachment, int? version)
            {
                await using var command = new NpgsqlCommand(
                    "INSERT INTO authority.record_content_dispositions (record_content_disposition_id, organization_id, form_record_id, disposition_kind_name, disposed_before_content_revision, "
                    + "retention_purge_authorization_id, content_disposed_on, disposed_file_attachment_id, disposed_attachment_version_number) VALUES (gen_random_uuid(), @org, @record, @kind, 3, gen_random_uuid(), now(), @attachment, @version)", connection);
                command.Parameters.AddWithValue("org", org);
                command.Parameters.AddWithValue("record", record);
                command.Parameters.AddWithValue("kind", kind);
                command.Parameters.AddWithValue("attachment", (object?)attachment ?? DBNull.Value);
                command.Parameters.AddWithValue("version", (object?)version ?? DBNull.Value);
                await command.ExecuteNonQueryAsync(Ct);
            }

            var attachmentId = heads[0].Attachments.Keys.Single();
            await InsertAsync(heads[0].FormRecordId, RecordContentDispositionKinds.AttachmentVersionDisposed, attachmentId, 1);
            await InsertAsync(heads[0].FormRecordId, RecordContentDispositionKinds.AttachmentVersionDisposed, attachmentId, 2);
            await InsertAsync(heads[1].FormRecordId, RecordContentDispositionKinds.AttachmentVersionDisposed, heads[1].Attachments.Keys.Single(), 1);
            await InsertAsync(heads[2].FormRecordId, RecordContentDispositionKinds.RecordPurged, null, null);
        }

        await using var scope = await RuntimeStore().BeginScopeAsync(Ct);
        var counts = await scope.Retention.GetAttachmentDispositionCountsAsync(org, [.. heads.Select(h => h.FormRecordId)], Ct);

        Assert.Equal(2, counts.Count);
        Assert.Equal(2, counts[heads[0].FormRecordId]);
        Assert.Equal(1, counts[heads[1].FormRecordId]);
        Assert.False(counts.ContainsKey(heads[2].FormRecordId));
        Assert.Empty(await scope.Retention.GetAttachmentDispositionCountsAsync(Guid.CreateVersion7(), [.. heads.Select(h => h.FormRecordId)], Ct));
    }

    [Fact]
    public async Task DocSecRetainedInventoryLockHoldIsMeasuredOnARealisticDataset()
    {
        Require();
        var report = new Dictionary<string, object?>(StringComparer.Ordinal);

        // Scenario A: a governance publication at the record limit.
        var publication = await DocSecOrganizationAsync();
        var seeding = Stopwatch.StartNew();
        var heads = await SeedInventoryDatasetAsync(publication, records: 2000, revisions: 25, attachments: 2, fields: 8);
        seeding.Stop();
        var runs = new List<Dictionary<string, object?>>();
        for (var run = 1; run <= 3; run++)
        {
            var (hold, perRecord, leaves, retained) = await MeasureInventoriesAsync(publication, heads);
            Assert.Equal(heads.Count * (24 + 12), retained); // attachment 0: versions 1..24 retained; attachment 1: 1..12
            Assert.Equal(heads.Count * 25L * 2, leaves);
            var (revalidation, outside) = await MeasureLockedRevalidationAsync(publication, heads);
            runs.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["run"] = run, ["lock_hold_ms"] = Math.Round(hold, 1), ["lock_hold_after_item3_ms"] = Math.Round(revalidation, 1), ["inventories_outside_lock_ms"] = Math.Round(outside, 1), ["per_record_p50_ms"] = Math.Round(InventoryPercentile(perRecord, 0.5), 3),
                ["per_record_p95_ms"] = Math.Round(InventoryPercentile(perRecord, 0.95), 3), ["per_record_max_ms"] = Math.Round(perRecord.Max(), 3), ["attachment_leaves_read"] = leaves, ["retained_versions"] = retained,
            });
        }

        report["scenario_a"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["records"] = heads.Count, ["revisions_per_record"] = 25, ["attachments_per_record"] = 2, ["field_leaves_per_commit"] = 8,
            ["commits"] = heads.Count * 25, ["leaf_rows"] = heads.Count * 25 * 10, ["seed_ms"] = seeding.ElapsedMilliseconds, ["runs"] = runs,
            ["plans_one_record"] = await InventoryPlansAsync(publication, heads[0].FormRecordId, heads[0].ContentRevision),
        };

        // Scenario B: one record at the per-record history bound.
        var bound = await DocSecOrganizationAsync();
        var longHead = (await SeedInventoryDatasetAsync(bound, records: 1, revisions: 10_000, attachments: 3, fields: 5)).Single();
        var single = new List<Dictionary<string, object?>>();
        for (var run = 1; run <= 3; run++)
        {
            var (hold, _, leaves, retained) = await MeasureInventoriesAsync(bound, [longHead]);
            Assert.Equal(30_000, leaves);
            Assert.Equal((10_000 - 1) + (5_000 - 1) + (3_334 - 1), retained);
            single.Add(new Dictionary<string, object?>(StringComparer.Ordinal) { ["run"] = run, ["lock_hold_ms"] = Math.Round(hold, 1), ["attachment_leaves_read"] = leaves, ["retained_versions"] = retained });
        }

        report["scenario_b"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["records"] = 1, ["revisions"] = 10_000, ["attachments"] = 3, ["field_leaves_per_commit"] = 5, ["leaf_rows"] = 80_000, ["runs"] = single,
            ["plans"] = await InventoryPlansAsync(bound, longHead.FormRecordId, longHead.ContentRevision),
        };

        var json = JsonSerializer.Serialize(report, IndentedJson);
        Console.WriteLine(json);
        TestContext.Current.SendDiagnosticMessage(json);
        if (Environment.GetEnvironmentVariable("SECBL01_EVIDENCE_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "docsec-retained-inventory-measurement.json"), json, Ct);
        }
    }
}
