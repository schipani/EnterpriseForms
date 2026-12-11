using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// E3-M2b-1 CARV: the startup/readiness guard (M2-CARV-09, OD-M2-20/30), the store-adapter mapping of database fence refusals
/// (M2-CARV-07), the versioned connection application name, and the agreement between the EF model, the migration SQL and the
/// contract (§19.5). The database behaviour itself is proven against real PostgreSQL in docs/evidence/e3-m2b1-carv.
/// </summary>
public sealed class ContentAcceptanceRuleGuardTests
{
    private static readonly ContentAcceptanceRules.SchemaFacts Complete = new(MigrationApplied: true, ColumnsPresent: true, CommitCheckPresent: true, StateGuardEnabled: true, InstalledFloor: null, DataKeyLedgerApplied: true);

    // ---- M2-CARV-09: the decision ------------------------------------------------------------------------------------------

    public static TheoryData<string, bool, string> Decisions => new()
    {
        { "unknown", false, "ContentAcceptanceRulesUnverified" },
        { "complete, no floor", true, "content acceptance rules v3 (floor none)" },
        { "floor 1 below the build", true, "content acceptance rules v3 (floor 1)" }, // E3-M2d: a build accepts a lower floor (a minimum)
        { "floor 2 below the build", true, "content acceptance rules v3 (floor 2)" },
        { "floor equal to the build", true, "content acceptance rules v3 (floor 3)" }, // E3-M2e: CARV 3
        { "floor above the build", false, "ContentAcceptanceRuleFloorAboveBuild(floor=4, build=3)" },
        { "data-key ledger migration missing", false, "ContentDataKeyLedgerMigrationMissing" }, // E3-M2e (AM-12)
        { "data-key ledger migration unknown", false, "ContentDataKeyLedgerMigrationMissing" }, // unknown is not ready
        { "migration missing", false, "ContentAcceptanceRuleMigrationMissing" },
        { "columns missing", false, "ContentAcceptanceRuleSchemaIncomplete" },
        { "commit check missing", false, "ContentAcceptanceRuleSchemaIncomplete" },
        { "state guard disabled or missing", false, "ContentAcceptanceRuleStateGuardMissing" },
    };

    private static ContentAcceptanceRules.SchemaFacts? FactsFor(string scenario) => scenario switch
    {
        "unknown" => null,
        "complete, no floor" => Complete,
        "floor 1 below the build" => Complete with { InstalledFloor = 1 },
        "floor 2 below the build" => Complete with { InstalledFloor = 2 },
        "floor equal to the build" => Complete with { InstalledFloor = 3 },
        "floor above the build" => Complete with { InstalledFloor = 4 },
        "data-key ledger migration missing" => Complete with { DataKeyLedgerApplied = false },
        "data-key ledger migration unknown" => Complete with { DataKeyLedgerApplied = null },
        "migration missing" => Complete with { MigrationApplied = false },
        "columns missing" => Complete with { ColumnsPresent = false },
        "commit check missing" => Complete with { CommitCheckPresent = false },
        "state guard disabled or missing" => Complete with { StateGuardEnabled = false },
        _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
    };

    [Theory]
    [MemberData(nameof(Decisions))]
    public void TheGuardIsReadyOnlyForACompleteFenceAtOrBelowThisBuild(string scenario, bool ready, string detail) =>
        Assert.Equal((ready, detail), ContentAcceptanceRules.Evaluate(FactsFor(scenario)));

    [Fact]
    public void TheApprovedRecheckIntervalIsThirtySeconds() => Assert.Equal(TimeSpan.FromSeconds(30), ContentAcceptanceRules.ReadinessRecheckInterval); // OD-M2-30

    private sealed class FakeReader : IContentAcceptanceRuleSchemaReader
    {
        public Func<ContentAcceptanceRules.SchemaFacts> Next { get; set; } = () => Complete;

        public int Reads { get; private set; }

        public Task<ContentAcceptanceRules.SchemaFacts> ReadAsync(CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(Next());
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task ARunningInstanceBecomesNotReadyWhenANewerFloorAppearsOrTheFenceCannotBeRead()
    {
        var reader = new FakeReader();
        var clock = new ManualClock();
        var guard = new ContentAcceptanceRuleGuard(reader, clock, NullLogger<ContentAcceptanceRuleGuard>.Instance);
        Assert.Equal((false, "ContentAcceptanceRulesUnverified"), guard.Current); // before the first (startup) evaluation

        Assert.True((await guard.RefreshAsync(CancellationToken.None)).Ready);
        Assert.True(guard.Current.Ready);

        reader.Next = () => Complete with { InstalledFloor = 4 }; // a newer floor installed while this instance runs
        clock.Now += ContentAcceptanceRules.ReadinessRecheckInterval;
        await guard.RefreshAsync(CancellationToken.None);
        Assert.Equal((false, "ContentAcceptanceRuleFloorAboveBuild(floor=4, build=3)"), guard.Current);

        reader.Next = () => throw new NpgsqlException("unreachable");
        clock.Now += ContentAcceptanceRules.ReadinessRecheckInterval;
        await guard.RefreshAsync(CancellationToken.None);
        Assert.Equal((false, "ContentAcceptanceRulesUnverified"), guard.Current);

        reader.Next = () => Complete with { InstalledFloor = 1 };
        await guard.RefreshAsync(CancellationToken.None);
        Assert.True(guard.Current.Ready);

        clock.Now += ContentAcceptanceRuleGuard.MaximumDecisionAge + TimeSpan.FromSeconds(1); // the monitor stopped refreshing
        Assert.Equal((false, "ContentAcceptanceRulesStale"), guard.Current);
    }

    [Fact]
    public async Task TheMonitorEvaluatesTheGuardAtStartup()
    {
        var reader = new FakeReader();
        var guard = new ContentAcceptanceRuleGuard(reader, TimeProvider.System, NullLogger<ContentAcceptanceRuleGuard>.Instance);
        using var monitor = new ContentAcceptanceRuleMonitor(guard, TimeProvider.System);
        await monitor.StartAsync(CancellationToken.None);
        try
        {
            for (var i = 0; i < 100 && !guard.Current.Ready; i++)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }

            Assert.True(guard.Current.Ready);
            Assert.Equal(1, reader.Reads); // the next read is a full interval away
        }
        finally
        {
            await monitor.StopAsync(CancellationToken.None);
        }
    }

    // ---- M2-CARV-07: database refusals --------------------------------------------------------------------------------------

    private sealed class CapturingAlerts : ISecurityAlertSink
    {
        public List<SecurityAlert> Raised { get; } = [];

        public void Raise(SecurityAlert alert) => Raised.Add(alert);
    }

    private static DbUpdateException Refusal(string sqlState, string? constraint) =>
        new("save failed", new PostgresException("refused", "ERROR", "ERROR", sqlState, constraintName: constraint));

    public static TheoryData<string> FenceObjects =>
    [
        "ck_content_operation_commit_rule_version", "trg_content_operation_rule_state_guard", "ck_content_operation_rule_floor_v1", "ck_content_operation_rule_floor_v12",
    ];

    [Theory]
    [MemberData(nameof(FenceObjects))]
    public void ADatabaseFenceRefusalBecomesOperationRulesOutdatedAndRaisesAnAlert(string fenceObject)
    {
        var alerts = new CapturingAlerts();
        var translated = ContentAcceptanceRuleRefusals.Translate(Refusal("23514", fenceObject), alerts);

        Assert.NotNull(translated);
        Assert.Equal((AuthorityErrorCodes.OperationRulesOutdated, 409, false), (translated.ErrorCode, translated.HttpStatusCode, translated.Retryable));
        var alert = Assert.Single(alerts.Raised);
        Assert.Equal((ContentAcceptanceRuleRefusals.AlertKind, "Critical"), (alert.AlertKind, alert.Severity));
        Assert.Contains(fenceObject, alert.Summary, StringComparison.Ordinal);
    }

    public static TheoryData<string, string?> OtherErrors => new()
    {
        { "23514", "ck_content_operation_state" }, // another CHECK of the same table
        { "23514", "ck_content_operation_rule_floor_vx" },
        { "23514", "ck_content_operation_rule_floor_v" },
        { "23514", null },
        { "23505", "ck_content_operation_commit_rule_version" }, // not a check violation
        { "55P03", null },
    };

    [Theory]
    [MemberData(nameof(OtherErrors))]
    public void AnyOtherDatabaseErrorIsLeftUnchangedAndRaisesNoAlert(string sqlState, string? constraint)
    {
        var alerts = new CapturingAlerts();
        Assert.Null(ContentAcceptanceRuleRefusals.Translate(Refusal(sqlState, constraint), alerts));
        Assert.Empty(alerts.Raised);
    }

    // ---- versioned application name (§19.9 step 3) ------------------------------------------------------------------------

    [Theory]
    [InlineData("Host=db;Database=authority;Username=authority_runtime", "authority carv-v3")]
    [InlineData("Host=db;Database=authority;Username=authority_runtime;Application Name=authority-api", "authority-api carv-v3")]
    [InlineData("Host=db;Database=authority;Username=authority_runtime;Application Name=authority-api carv-v3", "authority-api carv-v3")]
    [InlineData("Host=db;Database=authority;Username=authority_runtime;Application Name=authority-api carv-v2", "authority-api carv-v3")]
    [InlineData("Host=db;Database=authority;Username=authority_runtime;Application Name=authority-api carv-v1", "authority-api carv-v3")] // E3-M2d: a stale marker is replaced, never kept beside the build's
    public void StoreConnectionsCarryTheBuildRuleVersion(string configured, string applicationName) =>
        Assert.Equal(applicationName, new NpgsqlConnectionStringBuilder(ContentAcceptanceRuleConnection.WithVersionedApplicationName(configured)).ApplicationName);

    [Fact]
    public void AMissingConnectionStringStaysMissing() => Assert.Null(ContentAcceptanceRuleConnection.WithVersionedApplicationName(null));

    // ---- model, migration and contract agree (§19.5) ------------------------------------------------------------------------

    [Fact]
    public void TheModelMigrationAndContractSqlAgree()
    {
        var options = new DbContextOptionsBuilder<AuthorityDbContext>()
            .UseNpgsql("Host=unit-test.invalid;Database=unused;Username=unused;Password=unused", n => n.MigrationsHistoryTable("ef_migrations_history", AuthorityDbContext.SchemaName))
            .Options;
        using var context = new AuthorityDbContext(options);
        var entity = context.GetService<IDesignTimeModel>().Model.GetEntityTypes().Single(e => e.ClrType == typeof(ContentChangeOperation));
        Assert.Equal(ContentAcceptanceRuleSql.CommitCheckSql, entity.GetCheckConstraints().Single(c => c.Name == ContentAcceptanceRules.DatabaseObjects.CommitCheck).Sql);
        Assert.Equal(ContentAcceptanceRuleSql.PositiveCheckSql, entity.GetCheckConstraints().Single(c => c.Name == ContentAcceptanceRules.DatabaseObjects.PositiveCheck).Sql);
        foreach (var column in new[] { ContentAcceptanceRules.DatabaseObjects.PrepareColumn, ContentAcceptanceRules.DatabaseObjects.CommitColumn })
        {
            var property = entity.GetProperties().Single(p => p.GetColumnName() == column);
            Assert.True(property.IsNullable);
            Assert.Equal(typeof(int?), property.ClrType);
        }

        // The Up SQL creates exactly the modelled CHECKs (verbatim), the two-valued terms, the state guard and its REVOKE.
        var up = ContentAcceptanceRuleSql.UpSql.Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.StartsWith("SET LOCAL lock_timeout = '5s';", up, StringComparison.Ordinal);
        Assert.Contains("ADD CONSTRAINT ck_content_operation_rule_versions_positive\n        CHECK (" + ContentAcceptanceRuleSql.PositiveCheckSql + "),", up, StringComparison.Ordinal);
        Assert.Contains("ADD CONSTRAINT ck_content_operation_commit_rule_version\n        CHECK (" + ContentAcceptanceRuleSql.CommitCheckSql + ");", up, StringComparison.Ordinal);
        Assert.Contains("prepare_acceptance_rule_version IS NOT NULL AND commit_acceptance_rule_version IS NOT NULL", up, StringComparison.Ordinal);
        Assert.Contains("AND commit_acceptance_rule_version = prepare_acceptance_rule_version", up, StringComparison.Ordinal);
        Assert.DoesNotContain(">= COALESCE", up, StringComparison.Ordinal); // D-3: never the ">=" commit rule
        Assert.Contains("BEFORE INSERT OR UPDATE ON authority.content_change_operations", up, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.content_operation_rule_state_guard() FROM PUBLIC;", up, StringComparison.Ordinal);
        Assert.Contains("SET search_path = pg_catalog, pg_temp", up, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", up, StringComparison.Ordinal);
        Assert.Contains("floors are never lowered", ContentAcceptanceRuleSql.DownSql, StringComparison.Ordinal);
    }

    [Fact]
    public void NoMigrationInstallsAFloorAndTheExplicitMigrationSequenceIsPreserved()
    {
        var migrations = Directory.EnumerateFiles(RepositoryRoot("src", "authority", "AuthorizationAuthority.Infrastructure", "Persistence", "Migrations"), "*.cs").ToList();
        Assert.DoesNotContain(migrations, f => File.ReadAllText(f).Contains("ck_content_operation_rule_floor", StringComparison.Ordinal)); // OD-M2-21: M2b-1F is a separate release
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix + "1", ContentAcceptanceRuleSql.UpSql, StringComparison.Ordinal);
        var ids = migrations.Select(Path.GetFileNameWithoutExtension).Where(n => n is not null && !n.EndsWith(".Designer", StringComparison.Ordinal) && n != "AuthorityDbContextModelSnapshot").Order(StringComparer.Ordinal).ToList();
        // BL-DOCSEC-01 DS-2a (owner-approved journal revision-0 fix): one check constraint, journal_stream_revision > 0, on the security journal.
        // No function, no trigger, no grant, no content acceptance floor.
        Assert.Equal("20261210053615_AuthorityBlDocSec01Ds2aJournalRevisionPositive", ids[^1]);
        var journalRevision = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261210053615_AuthorityBlDocSec01Ds2aJournalRevisionPositive.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, journalRevision, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT ", journalRevision, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", journalRevision, StringComparison.Ordinal);
        Assert.Equal(1, CountOf(journalRevision, "journal_stream_revision > 0"));
        ids = ids.Take(ids.Count - 1).ToList();
        // BL-DOCSEC-01 DS-2a (C-255, owner-approved write-once guard): the bound export job, authorization and manifest digest of an
        // offboarding case are write-once through one separate guard (search_path pinned, not a definer function, not executable by PUBLIC);
        // its only SQL is that guard; no content acceptance floor.
        Assert.Equal("20261206070000_AuthorityBlDocSec01OffboardingExportBindingWriteOnce", ids[^1]);
        var exportBinding = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261206070000_AuthorityBlDocSec01OffboardingExportBindingWriteOnce.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, exportBinding, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", exportBinding, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT", exportBinding, StringComparison.Ordinal);
        Assert.DoesNotContain("UPDATE authority.", exportBinding, StringComparison.Ordinal);
        Assert.Contains("LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp", exportBinding, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_offboarding_case_export_binding_update() FROM PUBLIC;", exportBinding, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // BL-DOCSEC-01 DS-2a WP-D (C-255): a published export records its document inventory (four counts and a digest, one check
        // constraint) and a separate guard binds them once with the publication (search_path pinned, not a definer function, not
        // executable by PUBLIC); no content acceptance floor.
        Assert.Equal("20261206045719_AuthorityBlDocSec01ExportDocumentInventory", ids[^1]);
        var documentInventory = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261206045719_AuthorityBlDocSec01ExportDocumentInventory.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, documentInventory, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", documentInventory, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT", documentInventory, StringComparison.Ordinal);
        Assert.Contains("LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp", documentInventory, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_export_authorization_document_inventory_update() FROM PUBLIC;", documentInventory, StringComparison.Ordinal);
        Assert.Contains("ck_export_authorization_document_inventory", documentInventory, StringComparison.Ordinal);
        Assert.Contains("\"published_document_inventory_sha256\"", documentInventory, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();
        // BL-DOCSEC-01 DS-2a (C-255): an offboarding case records its verification preview, binding exclusion inventory and disposition
        // evidence generations, an approval its statement schema and destruction acknowledgement (columns, check constraints, the relaxed
        // operator-stage index), and two separate guards bind them (search_path pinned, not definer functions, not executable by PUBLIC);
        // existing rows are not rewritten; no content acceptance floor.
        Assert.Equal("20261206045557_AuthorityBlDocSec01OffboardingDestructionAcknowledgement", ids[^1]);
        var destruction = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261206045557_AuthorityBlDocSec01OffboardingDestructionAcknowledgement.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, destruction, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", destruction, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT", destruction, StringComparison.Ordinal);
        Assert.DoesNotContain("UPDATE authority.", destruction, StringComparison.Ordinal);
        Assert.Contains("LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp", destruction, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_offboarding_case_disposition_evidence_update() FROM PUBLIC;", destruction, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_offboarding_approval_acknowledgement_update() FROM PUBLIC;", destruction, StringComparison.Ordinal);
        Assert.Contains("ck_offboarding_exclusion_inventory", destruction, StringComparison.Ordinal);
        Assert.Contains("ck_offboarding_disposition_evidence", destruction, StringComparison.Ordinal);
        Assert.Contains("ck_offboarding_approval_acknowledgement", destruction, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();
        // BL-DOCSEC-01 DS-2a (owner decision C-255): the excluded challenged record count joins the import source binding (two columns, the two
        // check constraints re-created, the source guard replaced; search_path pinned, not a definer function); no content acceptance floor.
        Assert.Equal("20261206044404_AuthorityBlDocSec01PartialImportExcludedChallenged", ids[^1]);
        var excludedImport = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261206044404_AuthorityBlDocSec01PartialImportExcludedChallenged.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, excludedImport, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", excludedImport, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT", excludedImport, StringComparison.Ordinal);
        Assert.Contains("LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp", excludedImport, StringComparison.Ordinal);
        Assert.Contains("source_excluded_challenged_record_count", excludedImport, StringComparison.Ordinal);
        Assert.Contains("ck_import_authorization_source", excludedImport, StringComparison.Ordinal);
        Assert.Contains("ck_import_identity_mapping_approval_partial", excludedImport, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // BL-DOCSEC-01 DS-2a AI review (M-1, M-2, m-1 to m-3): the key check on key registrations, the protection-change journal reference and
        // pending reservation count, the unlock's gate digest and issuing journal entry. Two deferred constraint triggers (a protection change
        // names the journal entry that authorized it; an unlock names the DocumentUnlockIssued entry of its issuance) and the unlock guard is
        // replaced so the two new unlock columns are frozen. Every function pins its search_path, is not a definer function and is not
        // executable by PUBLIC; no grant (the column-level unlock UPDATE grant is in AuthorityRuntimeGrants), no content acceptance floor.
        Assert.Equal("20261206032948_AuthorityBlDocSec01Ds2aPinIntegrity", ids[^1]);
        var pinIntegrity = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261206032948_AuthorityBlDocSec01Ds2aPinIntegrity.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, pinIntegrity, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", pinIntegrity, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT ", pinIntegrity, StringComparison.Ordinal);
        Assert.Equal(1, CountOf(pinIntegrity, "CREATE FUNCTION authority.require_document_protection_change_journal() RETURNS trigger"));
        Assert.Equal(1, CountOf(pinIntegrity, "CREATE FUNCTION authority.require_document_unlock_issuance() RETURNS trigger"));
        Assert.Equal(1, CountOf(pinIntegrity, "CREATE OR REPLACE FUNCTION authority.guard_document_access_unlock_write() RETURNS trigger"));
        Assert.Equal(3, CountOf(pinIntegrity, "LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp"));
        Assert.Equal(2, CountOf(pinIntegrity, "DEFERRABLE INITIALLY DEFERRED"));
        Assert.Equal(1, CountOf(pinIntegrity, "REVOKE ALL ON FUNCTION authority.require_document_protection_change_journal() FROM PUBLIC;"));
        Assert.Equal(1, CountOf(pinIntegrity, "REVOKE ALL ON FUNCTION authority.require_document_unlock_issuance() FROM PUBLIC;"));
        Assert.Equal(1, CountOf(pinIntegrity, "REVOKE ALL ON FUNCTION authority.guard_document_access_unlock_write() FROM PUBLIC;"));
        Assert.Equal(1, CountOf(pinIntegrity, "OR NEW.issued_by_security_journal_entry_id IS DISTINCT FROM OLD.issued_by_security_journal_entry_id"));
        ids = ids.Take(ids.Count - 1).ToList();

        // BL-DOCSEC-01 DS-2a review M1 (owner decision): an import authorization records its archive source and the partial-package
        // acknowledgement, a mapping approval its acknowledgement (columns and check constraints), and a separate guard freezes the import
        // source (search_path pinned, not a definer function, not executable by PUBLIC); no content acceptance floor.
        Assert.Equal("20261206023645_AuthorityBlDocSec01PartialImportAcknowledgement", ids[^1]);
        var partialImport = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261206023645_AuthorityBlDocSec01PartialImportAcknowledgement.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, partialImport, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", partialImport, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT", partialImport, StringComparison.Ordinal);
        Assert.Contains("LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp", partialImport, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_import_authorization_source_update() FROM PUBLIC;", partialImport, StringComparison.Ordinal);
        Assert.Contains("ck_import_authorization_source", partialImport, StringComparison.Ordinal);
        Assert.Contains("ck_import_identity_mapping_approval_partial", partialImport, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // BL-DOCSEC-01 DS-2a (C-254): Protected documents. PIN columns on registrations, pending-verifier columns on intents, the unlock and
        // attempt tables; the intent guard is replaced (pending verifier and bound credential revision frozen) and two new guards are added
        // (registrations, unlocks). Every function pins its search_path, is not a definer function and is not executable by PUBLIC; no grant,
        // no content acceptance floor.
        Assert.Equal("20261206014808_AuthorityBlDocSec01Ds2aProtectedPin", ids[^1]);
        var protectedPin = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261206014808_AuthorityBlDocSec01Ds2aProtectedPin.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, protectedPin, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", protectedPin, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT ", protectedPin, StringComparison.Ordinal);
        Assert.Equal(2, CountOf(protectedPin, "CREATE OR REPLACE FUNCTION authority.guard_document_attachment_intent_transition() RETURNS trigger"));
        Assert.Equal(1, CountOf(protectedPin, "CREATE FUNCTION authority.guard_document_security_registration_write() RETURNS trigger"));
        Assert.Equal(1, CountOf(protectedPin, "CREATE FUNCTION authority.guard_document_access_unlock_write() RETURNS trigger"));
        Assert.Equal(4, CountOf(protectedPin, "LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp"));
        Assert.Equal(1, CountOf(protectedPin, "REVOKE ALL ON FUNCTION authority.guard_document_security_registration_write() FROM PUBLIC;"));
        Assert.Equal(1, CountOf(protectedPin, "REVOKE ALL ON FUNCTION authority.guard_document_access_unlock_write() FROM PUBLIC;"));
        Assert.Equal(1, CountOf(protectedPin, "OR NEW.bound_pin_credential_revision IS DISTINCT FROM OLD.bound_pin_credential_revision"));
        Assert.Contains("\"document_access_unlocks\"", protectedPin, StringComparison.Ordinal);
        Assert.Contains("\"document_pin_attempts\"", protectedPin, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();


        // BL-DOCSEC-01 DS-2a (C-254): a published export records its re-verified withheld documents (two columns, one check constraint)
        // and a separate guard binds them once with the publication (search_path pinned, not a definer function, not executable by PUBLIC);
        // no content acceptance floor.
        Assert.Equal("20261206013844_AuthorityBlDocSec01ExportWithheldDocuments", ids[^1]);
        var exportWithheld = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261206013844_AuthorityBlDocSec01ExportWithheldDocuments.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, exportWithheld, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", exportWithheld, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT", exportWithheld, StringComparison.Ordinal);
        Assert.Contains("LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp", exportWithheld, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_export_authorization_withheld_update() FROM PUBLIC;", exportWithheld, StringComparison.Ordinal);
        Assert.Contains("ck_export_authorization_withheld", exportWithheld, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // BL-DOCSEC-01 DS-1 AI review items 1 and 2 (C-253): an Import intent records its binding basis (one nullable column, one check
        // constraint) and the intent guard is replaced so the import document ordinal and the basis are frozen. Its only SQL is that guard:
        // CREATE OR REPLACE of the same function (search_path pinned, not a definer function, not executable by PUBLIC), in Up and in Down.
        Assert.Equal("20261205184253_AuthorityBlDocSec01ImportBindingBasis", ids[^1]);
        var importBindingBasis = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261205184253_AuthorityBlDocSec01ImportBindingBasis.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, importBindingBasis, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", importBindingBasis, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT", importBindingBasis, StringComparison.Ordinal);
        Assert.DoesNotContain("CREATE TRIGGER", importBindingBasis, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP ", importBindingBasis, StringComparison.Ordinal);
        Assert.Equal(2, CountOf(importBindingBasis, "migrationBuilder.Sql("));
        Assert.Equal(2, CountOf(importBindingBasis, "CREATE OR REPLACE FUNCTION authority.guard_document_attachment_intent_transition() RETURNS trigger"));
        Assert.Equal(2, CountOf(importBindingBasis, "LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp"));
        Assert.Equal(2, CountOf(importBindingBasis, "REVOKE ALL ON FUNCTION authority.guard_document_attachment_intent_transition() FROM PUBLIC;"));
        Assert.Equal(1, CountOf(importBindingBasis, "OR NEW.import_attachment_ordinal IS DISTINCT FROM OLD.import_attachment_ordinal"));
        Assert.Equal(1, CountOf(importBindingBasis, "OR NEW.import_binding_basis_name IS DISTINCT FROM OLD.import_binding_basis_name"));
        Assert.Contains("import_binding_basis_name IN ('ProducerChain','Phase1Fallback')", importBindingBasis, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // BL-DOCSEC-01 DS-1 AI review N-2 (C-253): an Import intent records its approved manifest document (one nullable column, one partial
        // unique index, one check constraint; no function, trigger or privilege); no content acceptance floor.
        Assert.Equal("20261205181000_AuthorityBlDocSec01ImportAttachmentOrdinal", ids[^1]);
        var importAttachmentOrdinal = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261205181000_AuthorityBlDocSec01ImportAttachmentOrdinal.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, importAttachmentOrdinal, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", importAttachmentOrdinal, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT", importAttachmentOrdinal, StringComparison.Ordinal);
        Assert.DoesNotContain("migrationBuilder.Sql(", importAttachmentOrdinal, StringComparison.Ordinal);
        Assert.Contains("\"import_attachment_ordinal\"", importAttachmentOrdinal, StringComparison.Ordinal);
        Assert.Contains("uq_document_attachment_intent_import_document", importAttachmentOrdinal, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // BL-DOCSEC-01 DS-1 review 2 B-m5 (C-253): the Import intent shape admits a later imported version (check constraint only; no
        // function, trigger or privilege); no content acceptance floor.
        Assert.Equal("20261205172525_AuthorityBlDocSec01ImportVersionIntents", ids[^1]);
        var importVersionIntents = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261205172525_AuthorityBlDocSec01ImportVersionIntents.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, importVersionIntents, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", importVersionIntents, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT", importVersionIntents, StringComparison.Ordinal);
        Assert.Contains("(replaced_attachment_version_number IS NULL OR replaced_attachment_version_number >= 1) AND import_authorization_id IS NOT NULL", importVersionIntents, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // BL-DOCSEC-01 DS-1 review note 7 (C-253): the legacy set cannot grow after the activation (guard trigger only; not SECURITY
        // DEFINER, not executable by PUBLIC); no content acceptance floor.
        Assert.Equal("20261205162028_AuthorityBlDocSec01LegacySetGuard", ids[^1]);
        var legacySetGuard = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261205162028_AuthorityBlDocSec01LegacySetGuard.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, legacySetGuard, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", legacySetGuard, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_document_security_legacy_attachment_insert() FROM PUBLIC;", legacySetGuard, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // BL-DOCSEC-01 DS-1 (C-253): document security policy, intents, registrations and legacy set, their guard triggers and the
        // extended publication guard (not SECURITY DEFINER); no content acceptance floor.
        Assert.Equal("20261205151807_AuthorityBlDocSec01DocumentSecurityFoundations", ids[^1]);
        var documentSecurity = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261205151807_AuthorityBlDocSec01DocumentSecurityFoundations.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, documentSecurity, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", documentSecurity, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_document_attachment_intent_transition() FROM PUBLIC;", documentSecurity, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_organization_document_security_policy_write() FROM PUBLIC;", documentSecurity, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // BL-LANG-01 (C-245): the per-organization language entitlement table, its guard trigger and runtime grants (not SECURITY DEFINER); no content acceptance floor.
        Assert.Equal("20261205000907_AuthorityBlLang01OrganizationLanguageEntitlements", ids[^1]);
        var languageEntitlements = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261205000907_AuthorityBlLang01OrganizationLanguageEntitlements.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, languageEntitlements, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", languageEntitlements, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // C17 re-review 2 (N-1, N-4, N-6): the bound hold ids written only with a re-evaluation, the grant guard bounding a target approval
        // by the request and the database clock, and the approval-time source owners (not SECURITY DEFINER); no content acceptance floor.
        Assert.Equal("20261204192625_AuthorityC17HoldIdsAndOwnerSnapshot", ids[^1]);
        var holdIds = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204192625_AuthorityC17HoldIdsAndOwnerSnapshot.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, holdIds, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", holdIds, StringComparison.Ordinal);
        Assert.Contains("NEW.target_approved_on < OLD.grant_requested_on OR NEW.target_approved_on > statement_timestamp() + interval '5 minutes'", holdIds, StringComparison.Ordinal);
        Assert.Contains("OLD.legal_hold_snapshot_hold_ids_json IS NOT NULL AND NEW.legal_hold_snapshot_hold_ids_json IS DISTINCT FROM OLD.legal_hold_snapshot_hold_ids_json", holdIds, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // C17 re-review (R-1, R-4, m10): the grant guard compares a target approval with its own time (replayable), the case guard lets the hold
        // snapshot change only with a later re-evaluation, the re-evaluation approvals and the operator-placed holds (not SECURITY DEFINER).
        Assert.Equal("20261204185028_AuthorityC17ReplayStepsAndHoldReevaluation", ids[^1]);
        var replaySteps = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204185028_AuthorityC17ReplayStepsAndHoldReevaluation.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, replaySteps, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", replaySteps, StringComparison.Ordinal);
        Assert.Contains("NEW.target_approved_on >= OLD.grant_expires_on", replaySteps, StringComparison.Ordinal);
        Assert.DoesNotContain("statement_timestamp() >= OLD.grant_expires_on", replaySteps[..replaySteps.IndexOf("protected override void Down", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("NEW.legal_holds_reevaluated_on IS NOT DISTINCT FROM OLD.legal_holds_reevaluated_on", replaySteps, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // C16-AIR-R02: the write-once first protection upgrade of a field (an update guard, not SECURITY DEFINER); no content acceptance floor.
        Assert.Equal("20261204173834_AuthorityC16FirstProtectionUpgrade", ids[^1]);
        var firstUpgrade = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204173834_AuthorityC16FirstProtectionUpgrade.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, firstUpgrade, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", firstUpgrade, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_field_protection_first_upgrade_update() FROM PUBLIC;", firstUpgrade, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // C17 fix round 2 (C17-M3/M5): the hold snapshot and verification columns, the case guard writing them once and the fence guard that
        // refuses a legal-hold release while the organization is frozen (not SECURITY DEFINER); no content acceptance floor.
        Assert.Equal("20261204171332_AuthorityC17OffboardingDispositionVerification", ids[^1]);
        var verification = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204171332_AuthorityC17OffboardingDispositionVerification.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, verification, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", verification, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_retention_legal_hold_release_fence() FROM PUBLIC;", verification, StringComparison.Ordinal);
        Assert.Contains("(OLD.legal_hold_snapshot_digest_hex IS NOT NULL AND NEW.legal_hold_snapshot_digest_hex IS DISTINCT FROM OLD.legal_hold_snapshot_digest_hex)", verification, StringComparison.Ordinal);
        Assert.Contains("s.organization_write_fence_enabled", verification, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // C17 (review C17-M7): the insert-only identity mapping approvals of migration imports, guarded by an update/delete trigger (not
        // SECURITY DEFINER, EXECUTE revoked from PUBLIC); no content acceptance floor.
        Assert.Equal("20261204161805_AuthorityC17ImportIdentityMappingApprovals", ids[^1]);
        var approvals = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204161805_AuthorityC17ImportIdentityMappingApprovals.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, approvals, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", approvals, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_import_identity_mapping_approval_update() FROM PUBLIC;", approvals, StringComparison.Ordinal);
        Assert.Contains("BEFORE UPDATE OR DELETE ON authority.import_identity_mapping_approvals", approvals, StringComparison.Ordinal);
        Assert.Contains("SET search_path = pg_catalog, pg_temp", approvals, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // Phase C16 (C16-AIR-01/02): the purge authorization's immutable scope, Authority-held legal holds and attachment-version dispositions,
        // with their update guards (not SECURITY DEFINER); no content acceptance floor.
        Assert.Equal("20261204155833_AuthorityC16RetentionScopeAndHolds", ids[^1]);
        var scopeAndHolds = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204155833_AuthorityC16RetentionScopeAndHolds.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, scopeAndHolds, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", scopeAndHolds, StringComparison.Ordinal);
        foreach (var guard in new[] { "guard_retention_purge_authorization_update", "guard_retention_legal_hold_update" })
        {
            Assert.Contains($"REVOKE ALL ON FUNCTION authority.{guard}() FROM PUBLIC;", scopeAndHolds, StringComparison.Ordinal);
        }

        // C16-AIR-R06: Down restores the previous authorization guard body (without the new scope columns) before dropping those columns.
        var down = scopeAndHolds[scopeAndHolds.IndexOf("protected override void Down", StringComparison.Ordinal)..];
        var restored = down.IndexOf("CREATE OR REPLACE FUNCTION authority.guard_retention_purge_authorization_update()", StringComparison.Ordinal);
        Assert.True(restored >= 0 && restored < down.IndexOf("authorized_scope_kind_name", StringComparison.Ordinal));
        var restoredBody = down[restored..down.IndexOf("$$;", restored, StringComparison.Ordinal)];
        Assert.DoesNotContain("authorized_", restoredBody, StringComparison.Ordinal);

        ids = ids.Take(ids.Count - 1).ToList();

        // C17 review fixes: offboarding counts and Cancel approvals, the case guard with its transition table and the data-governance grant
        // update/delete guard (C17-M8, not SECURITY DEFINER); no content acceptance floor.
        Assert.Equal("20261204155629_AuthorityC17OffboardingReviewFixes", ids[^1]);
        var reviewFixes = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204155629_AuthorityC17OffboardingReviewFixes.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, reviewFixes, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", reviewFixes, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_data_governance_grant_update() FROM PUBLIC;", reviewFixes, StringComparison.Ordinal);
        Assert.Contains("BEFORE UPDATE OR DELETE ON authority.data_governance_grants", reviewFixes, StringComparison.Ordinal);
        foreach (var transition in new[] { "('Requested','Approved'), ('Requested','Rejected'), ('Requested','Withdrawn')", "('Approved','Executed'), ('Approved','Withdrawn'), ('Approved','Revoked'), ('Executed','Revoked')" })
        {
            Assert.Contains(transition, reviewFixes, StringComparison.Ordinal);
        }

        foreach (var writeOnce in new[] { "approved_by_user_id", "grant_decided_on", "target_approved_by_user_id", "executed_export_authorization_id", "grant_executed_on", "grant_revoked_on", "grant_revocation_reason_code" })
        {
            Assert.Contains($"(OLD.{writeOnce} IS NOT NULL AND NEW.{writeOnce} IS DISTINCT FROM OLD.{writeOnce})", reviewFixes, StringComparison.Ordinal);
        }

        Assert.Contains("NEW.grant_revision <= OLD.grant_revision", reviewFixes, StringComparison.Ordinal);
        Assert.Contains("('HoldsEvaluated','Revoked')", reviewFixes, StringComparison.Ordinal); // the case transition table

        ids = ids.Take(ids.Count - 1).ToList();

        // Phase C15 outstanding: the record security policy and recovery request tables with their update guards (not SECURITY DEFINER);
        // no content acceptance floor.
        Assert.Equal("20261204142044_AuthorityC15bRecordSecurityPolicies", ids[^1]);
        var policies = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204142044_AuthorityC15bRecordSecurityPolicies.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, policies, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", policies, StringComparison.Ordinal);
        foreach (var guard in new[] { "guard_record_security_policy_update", "guard_record_challenge_recovery_request_update" })
        {
            Assert.Contains($"REVOKE ALL ON FUNCTION authority.{guard}() FROM PUBLIC;", policies, StringComparison.Ordinal);
        }

        ids = ids.Take(ids.Count - 1).ToList();

        // C17 (OD-AI-15): the data-governance grants table (no update guard function); no content acceptance floor.
        Assert.Equal("20261204041608_AuthorityC17DataGovernanceGrants", ids[^1]);
        var governance = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204041608_AuthorityC17DataGovernanceGrants.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, governance, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", governance, StringComparison.Ordinal);

        ids = ids.Take(ids.Count - 1).ToList();

        // Phase C16 (OD-AI-7): the registry check constraint admits Archived for form definitions only; no content acceptance floor.
        Assert.Equal("20261204033919_AuthorityC16FormArchive", ids[^1]);
        var archive = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204033919_AuthorityC16FormArchive.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, archive, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", archive, StringComparison.Ordinal);
        Assert.Contains("(resource_type_name = 'form_definition' AND resource_lifecycle_state = 'Archived')", archive, StringComparison.Ordinal);
        // C16 integration: the later migration keeps the earlier import migration's Abandoned state (union constraint).
        Assert.Contains("(resource_type_name = 'form_record' AND resource_lifecycle_state = 'Abandoned')", archive, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // Phase C16 AC-3: the operation intent and restore source columns, their CHECKs and the immutability guard (not SECURITY DEFINER);
        // no content acceptance floor.
        Assert.Equal("20261204033830_AuthorityC16OperationIntent", ids[^1]);
        var intents = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204033830_AuthorityC16OperationIntent.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, intents, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", intents, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_content_operation_intent() FROM PUBLIC;", intents, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // Phase C16: the retention purge authorizations, content dispositions and the purged-head column with their update guards (not
        // SECURITY DEFINER); no content acceptance floor.
        Assert.Equal("20261204033737_AuthorityC16RetentionPurge", ids[^1]);
        var retention = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204033737_AuthorityC16RetentionPurge.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, retention, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", retention, StringComparison.Ordinal);
        foreach (var guard in new[] { "guard_record_content_head_purge", "guard_retention_purge_authorization_update" })
        {
            Assert.Contains($"REVOKE ALL ON FUNCTION authority.{guard}() FROM PUBLIC;", retention, StringComparison.Ordinal);
        }
        ids = ids.Take(ids.Count - 1).ToList();

        // C17: organization offboarding cases and stage approvals with their update guards (not SECURITY DEFINER), the organization write
        // fence columns and the ORGANIZATION_OFFBOARDED session revocation reason; no content acceptance floor.
        Assert.Equal("20261204033730_AuthorityC17OrganizationOffboarding", ids[^1]);
        var offboarding = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204033730_AuthorityC17OrganizationOffboarding.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, offboarding, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", offboarding, StringComparison.Ordinal);
        foreach (var guard in new[] { "guard_organization_offboarding_case_update", "guard_organization_offboarding_approval_update" })
        {
            Assert.Contains($"REVOKE ALL ON FUNCTION authority.{guard}() FROM PUBLIC;", offboarding, StringComparison.Ordinal);
        }
        ids = ids.Take(ids.Count - 1).ToList();

        // Phase C16: the import operator approvals with their update guard and the abandoned-registration guard (not SECURITY DEFINER); no
        // content acceptance floor.
        Assert.Equal("20261204033442_AuthorityC16ImportOperatorApprovals", ids[^1]);
        var operatorApprovals = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261204033442_AuthorityC16ImportOperatorApprovals.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, operatorApprovals, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", operatorApprovals, StringComparison.Ordinal);
        foreach (var guard in new[] { "guard_import_operator_approval_update", "guard_abandoned_record_registration" })
        {
            Assert.Contains($"REVOKE ALL ON FUNCTION authority.{guard}() FROM PUBLIC;", operatorApprovals, StringComparison.Ordinal);
        }
        ids = ids.Take(ids.Count - 1).ToList();

        // Phase C15: the record access challenge, unlock and attempt tables with their update guards (not SECURITY DEFINER); no content
        // acceptance floor.
        Assert.Equal("20261203220824_AuthorityC15RecordAccessChallenges", ids[^1]);
        var challenges = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261203220824_AuthorityC15RecordAccessChallenges.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, challenges, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", challenges, StringComparison.Ordinal);
        foreach (var guard in new[] { "guard_record_access_challenge_update", "guard_record_access_unlock_update", "guard_record_challenge_attempt_update" })
        {
            Assert.Contains($"REVOKE ALL ON FUNCTION authority.{guard}() FROM PUBLIC;", challenges, StringComparison.Ordinal);
        }

        ids = ids.Take(ids.Count - 1).ToList();

        // Phase C14b: the organization catalogue heads, commands and bodies with their guards (not SECURITY DEFINER), and the immutable
        // catalogue fence of a content operation; no content acceptance floor.
        Assert.Equal("20261202230926_AuthorityC14bOrganizationCatalogueHeads", ids[^1]);
        var catalogues = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261202230926_AuthorityC14bOrganizationCatalogueHeads.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, catalogues, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", catalogues, StringComparison.Ordinal);
        foreach (var guard in new[] { "guard_organization_catalog_head", "guard_organization_catalog_head_revision", "guard_organization_catalog_command", "guard_content_operation_catalog_fence" })
        {
            Assert.Contains($"REVOKE ALL ON FUNCTION authority.{guard}() FROM PUBLIC;", catalogues, StringComparison.Ordinal);
        }

        ids = ids.Take(ids.Count - 1).ToList();

        // Phase C13 WP1: the import authorization tables and their two update guards (not SECURITY DEFINER); no content acceptance floor.
        Assert.Equal("20261129173220_AuthorityC13ImportAuthorizations", ids[^1]);
        var imports = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261129173220_AuthorityC13ImportAuthorizations.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, imports, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", imports, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_import_authorization_update() FROM PUBLIC;", imports, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_import_authorization_item_update() FROM PUBLIC;", imports, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // Phase C12 WP1: the export authorization tables and their two update guards (not SECURITY DEFINER); no content acceptance floor.
        Assert.Equal("20261129024351_AuthorityC12ExportAuthorizations", ids[^1]);
        var exports = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261129024351_AuthorityC12ExportAuthorizations.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, exports, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", exports, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_export_authorization_update() FROM PUBLIC;", exports, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION authority.guard_export_download_authorization_update() FROM PUBLIC;", exports, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();

        // C10 review D-1 (owner decision 1): three nullable attachment content evidence columns and two check constraints only.
        Assert.Equal("20261127084409_AuthorityC10AttachmentContentEvidence", ids[^1]);
        var contentEvidence = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261127084409_AuthorityC10AttachmentContentEvidence.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, contentEvidence, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", contentEvidence, StringComparison.Ordinal);
        Assert.DoesNotContain("migrationBuilder.Sql(", contentEvidence, StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 1).ToList();
        // C10 WP8 (Option A): two nullable attachment version columns only; C10 D6 before it: the record-targeted command column,
        // its immutability trigger (not SECURITY DEFINER) and two indexes. Neither installs a content acceptance floor.
        Assert.Equal("20261126235135_AuthorityC10AttachmentVersionEvidence", ids[^1]);
        Assert.Equal("20261126233832_AuthorityC10RecordTargetedCommands", ids[^2]);
        foreach (var name in new[] { "20261126235135_AuthorityC10AttachmentVersionEvidence.cs", "20261126233832_AuthorityC10RecordTargetedCommands.cs" })
        {
            var text = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == name));
            Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, text, StringComparison.Ordinal);
            Assert.DoesNotContain("SECURITY DEFINER", text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("migrationBuilder.Sql(", File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261126235135_AuthorityC10AttachmentVersionEvidence.cs")), StringComparison.Ordinal);
        ids = ids.Take(ids.Count - 2).ToList();
        // C10 M1-WP1 adds the share lifecycle guard and installs no content acceptance floor.
        Assert.Equal("20261125221220_AuthorityC10ShareExpiryCascade", ids[^1]);
        var shareExpiry = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261125221220_AuthorityC10ShareExpiryCascade.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, shareExpiry, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", shareExpiry, StringComparison.Ordinal);
        // C-188 BF-1: the form version publication migration installs only its two publication triggers.
        // Before it, C-188: the retained-field search approval migration (the binding backfill, the scope fence and the no-revival
        // trigger); before that, C8 M4-3 (C-165 R-4): the two additive timeline indexes.
        Assert.Equal("20261124103219_AuthorityC188FormVersionPublications", ids[^2]);
        var publications = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261124103219_AuthorityC188FormVersionPublications.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, publications, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", publications, StringComparison.Ordinal);
        Assert.Equal("20261124031236_AuthorityC188RetainedFieldSearchApprovals", ids[^3]);
        Assert.Equal("20261120081859_AuthoritySecurityCommandTimelineIndexes", ids[^4]);
        var retainedField = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261124031236_AuthorityC188RetainedFieldSearchApprovals.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, retainedField, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", retainedField, StringComparison.Ordinal);
        var timelineIndexes = File.ReadAllText(migrations.Single(f => Path.GetFileName(f) == "20261120081859_AuthoritySecurityCommandTimelineIndexes.cs"));
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, timelineIndexes, StringComparison.Ordinal);
        Assert.DoesNotContain("migrationBuilder.Sql(", timelineIndexes, StringComparison.Ordinal);
        Assert.Equal(2, timelineIndexes.Split("migrationBuilder.CreateIndex(").Length - 1);

        // SEC-BL-01 G08 (A-7 §27): the journal immutability migration follows the ledger migration and installs no floor either.
        Assert.Equal(JournalImmutabilitySql.MigrationId, ids[^5]);
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, JournalImmutabilitySql.UpSql + JournalImmutabilitySql.DownSql, StringComparison.Ordinal);
        Assert.Equal(ContentDataKeyLedgerSql.MigrationId, ids[^6]); // E3-M2e: the ledger migration follows the CARV migration and installs no floor (AM-1)
        Assert.Equal(ContentAcceptanceRuleSql.MigrationId, ids[^7]);
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, ContentDataKeyLedgerSql.TriggersSql, StringComparison.Ordinal);
        Assert.DoesNotContain(ContentAcceptanceRules.DatabaseObjects.FloorConstraintPrefix, ContentDataKeyLedgerSql.LockTimeoutSql + ContentDataKeyLedgerSql.DownGuardSql, StringComparison.Ordinal);
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static string RepositoryRoot(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CLAUDE.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine([directory?.FullName ?? throw new InvalidOperationException("repository root not found"), .. parts]);
    }
}
