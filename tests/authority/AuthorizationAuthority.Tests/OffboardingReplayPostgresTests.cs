using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.OrganizationOffboarding;
using AuthorizationAuthority.Application.Features.PlatformOperators;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using AuthorizationAuthority.Infrastructure.Archive;
using AuthorizationAuthority.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// C17 re-review R-1, on a real PostgreSQL 18 with the real migrations, guard triggers and runtime grants (not the in-memory store). An
/// AuthorityDb is restored two and more steps back (a TEMPLATE copy taken while the case was Frozen and the grant Requested); the platform
/// journal replay then re-applies the archived steps (Export, EvaluateHolds, Revoke and the grant's target approval and approval) one by one,
/// which the case and grant guards accept, while a collapsed jump is refused. The grant's target approval is replayed after the grant
/// expired, which the guard accepts because it compares the approval's own time (bounded by the request and the database clock, N-4). Gated on <c>C17_PG_ADMIN</c> (an administrative connection
/// string to a disposable PostgreSQL 18 server; the test creates and drops its own databases and runtime role).
/// </summary>
public sealed class OffboardingReplayPostgresTests
{
    private static readonly string? Admin = Environment.GetEnvironmentVariable("C17_PG_ADMIN");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Factory(string connection) : IDbContextFactory<AuthorityDbContext>
    {
        public AuthorityDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AuthorityDbContext>().UseNpgsql(connection).Options);
    }

    private sealed class Alerts : ISecurityAlertSink
    {
        public List<SecurityAlert> Raised { get; } = [];

        public void Raise(SecurityAlert alert) => Raised.Add(alert);
    }

    private static string Database(string connection, string database) => new NpgsqlConnectionStringBuilder(connection) { Database = database, Pooling = false }.ConnectionString;

    private static async Task ExecuteAsync(string connection, string sql)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, c);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task ARestoreTwoStagesBackReplaysStepByStepThroughTheRealGuards()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(Admin), "C17_PG_ADMIN not set (a disposable PostgreSQL 18 server)");
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var live = "c17_live_" + suffix;
        var restored = "c17_restored_" + suffix;
        var role = "c17_runtime_" + suffix;
        var password = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var server = Database(Admin!, "postgres");
        await ExecuteAsync(server, $"CREATE ROLE {role} LOGIN PASSWORD '{password}' NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS");
        await ExecuteAsync(server, $"CREATE DATABASE {live}");
        try
        {
            var adminLive = Database(Admin!, live);
            await using (var context = new AuthorityDbContext(new DbContextOptionsBuilder<AuthorityDbContext>().UseNpgsql(adminLive, n => n.MigrationsHistoryTable("ef_migrations_history", AuthorityDbContext.SchemaName)).Options))
            {
                await context.Database.MigrateAsync(Ct);
                AuthorityRuntimeGrants.Apply(context, role);
            }

            await ExecuteAsync(server, $"GRANT CONNECT ON DATABASE {live} TO {role}");
            string Runtime(string database) => new NpgsqlConnectionStringBuilder(Database(Admin!, database)) { Username = role, Password = password }.ConnectionString;

            // Seed: an organization, the requesting owner's binding, a Frozen case and a Requested grant whose target approval will come
            // before its expiry (the expiry passes before the replay).
            var org = Guid.CreateVersion7();
            var owner = Guid.CreateVersion7();
            var caseId = Guid.CreateVersion7();
            var grantId = Guid.CreateVersion7();
            var now = DateTimeOffset.UtcNow;
            await using (var context = new AuthorityDbContext(new DbContextOptionsBuilder<AuthorityDbContext>().UseNpgsql(adminLive).Options))
            {
                context.Add(new OrganizationAuthorizationState { OrganizationId = org, AuthorizationRevision = 1, ProjectionAppliedRevision = 1, ProjectionZedToken = "zed-1", OrganizationWriteFenceEnabled = true, OrganizationOffboardingCaseId = caseId }.WithJournalDigest());
                var binding = new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = org, AuthorityUserId = owner, IdentityIssuerUri = "https://issuer.test", IdentitySubjectIdentifier = owner.ToString("D"), IdentityBindingEnabled = true };
                context.Add(binding);
                await context.SaveChangesAsync(Ct);
                context.Add(new OrganizationOffboardingCase
                {
                    OrganizationOffboardingCaseId = caseId, OrganizationId = org, OffboardingStateName = OffboardingStates.Frozen, RequestedByAuthorityUserId = owner, RequestedByIdentityBindingId = binding.IdentityBindingId,
                    OffboardingReasonText = "The organization is closing its account", RequestIdempotencyKey = "c17-replay-" + suffix, RequestDigestSha256 = new byte[32],
                    ReceiptRecipientUserIdsJson = $"[\"{owner:D}\"]", OffboardingRequestedOn = now.AddHours(-3), OffboardingVerifiedOn = now.AddHours(-3), OffboardingApprovedOn = now.AddHours(-3),
                    OffboardingFrozenOn = now.AddHours(-2),
                });
                context.Add(new DataGovernanceGrant
                {
                    DataGovernanceGrantId = grantId, OrganizationId = org, ExportIntentName = ExportIntents.MigrationPackage, TargetOrganizationId = Guid.CreateVersion7(),
                    GrantRequestReason = "Migrate the organization to its new tenant", RequestedByUserId = owner, GrantRequestedOn = now.AddHours(-2), GrantExpiresOn = now.AddMinutes(-30),
                });
                await context.SaveChangesAsync(Ct);
            }

            // The restore point: a copy of the database taken now (two and more archived steps will follow).
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(server, $"CREATE DATABASE {restored} TEMPLATE {live}");
            await ExecuteAsync(server, $"GRANT CONNECT ON DATABASE {restored} TO {role}");

            // The live steps, each its own transaction and platform event, delivered to the archive.
            var archive = new InMemorySecurityEventArchive();
            var alerts = new Alerts();
            var liveStore = new AuthorityStore(new Factory(Runtime(live)), ContentAcceptancePolicy.Resolve(null, null));
            var liveJournal = new PlatformJournal(liveStore, archive, alerts, TimeProvider.System);
            async Task StepAsync(string kind, Action<OrganizationOffboardingCase?, DataGovernanceGrant?> change, bool grant)
            {
                await using var scope = await liveStore.BeginScopeAsync(Ct);
                var state = (await scope.LockOrganizationAsync(org, Ct))!;
                var head = await PlatformJournal.LockHeadAsync(scope, TimeProvider.System, Ct);
                var offboardingCase = grant ? null : await scope.OrganizationOffboarding.FindCaseAsync(caseId, Ct);
                var row = grant ? await scope.Exports.FindGrantAsync(grantId, Ct) : null;
                change(offboardingCase, row);
                if (offboardingCase is { AccessRevokedOn: { } revokedOn })
                {
                    await OffboardingRevocation.ApplyAsync(scope, org, offboardingCase, revokedOn, Ct);
                }

                PlatformJournal.Append(scope, head, kind, new { step = kind }, grant ? PlatformStateDelta.Governance([row!]) : PlatformStateDelta.Offboarding([offboardingCase!]), DateTimeOffset.UtcNow);
                await scope.CommitAsync(Ct);
                Assert.Equal("Anchored", await liveJournal.DeliverAsync(Ct));
            }

            var approver = Guid.CreateVersion7();
            // The target approval was recorded (an hour before) while the grant was open; the grant has expired since (no timing dependence).
            await StepAsync("GrantTargetApproved", (_, g) => { g!.TargetApprovedByUserId = Guid.CreateVersion7(); g.TargetApprovedOn = now.AddMinutes(-90); g.GrantRevision++; }, grant: true);
            await StepAsync("GrantApproved", (_, g) => { g!.GrantStatusName = DataGovernanceGrantStatuses.Approved; g.ApprovedByUserId = approver; g.GrantDecidedOn = DateTimeOffset.UtcNow; g.GrantRevision++; }, grant: true);
            await StepAsync("OffboardingExportCompleted", (c, _) => { c!.OffboardingStateName = OffboardingStates.Exported; c.OffboardingExportedOn = DateTimeOffset.UtcNow; c.CaseRowRevision++; }, grant: false);
            await StepAsync("OffboardingEvaluateHoldsCompleted", (c, _) =>
            {
                c!.OffboardingStateName = OffboardingStates.HoldsEvaluated;
                c.HoldsEvaluatedOn = DateTimeOffset.UtcNow;
                c.LegalHoldDeterminationName = LegalHoldDeterminations.NoHoldsKnown;
                c.LegalHoldReferenceText = "LEGAL-2026-17";
                c.LegalHoldSnapshotDigestHex = RetentionPurgeService.LegalHoldSnapshotDigest([]);
                c.LegalHoldSnapshotCount = 0;
                c.CaseRowRevision++;
            }, grant: false);
            await StepAsync("OffboardingRevokeCompleted", (c, _) => { c!.OffboardingStateName = OffboardingStates.Revoked; c.AccessRevokedOn = DateTimeOffset.UtcNow; c.CaseRowRevision++; }, grant: false);

            // A collapsed jump from the restored state is refused by the case guard (the reason the replay writes step by step).
            var collapsed = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(Database(Admin!, restored),
                $"UPDATE authority.organization_offboarding_cases SET offboarding_state_name = 'Revoked', access_revoked_on = now(), case_row_revision = case_row_revision + 1 WHERE organization_offboarding_case_id = '{caseId:D}'"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, collapsed.SqlState);

            // The restored database is behind the archive; the replay re-applies the five archived events through the real guards.
            NpgsqlConnection.ClearAllPools();
            var restoredStore = new AuthorityStore(new Factory(Runtime(restored)), ContentAcceptancePolicy.Resolve(null, null));
            var replay = await new PlatformJournal(restoredStore, archive, alerts, TimeProvider.System).ReplayAsync("c17-replay-test", Guid.CreateVersion7(), Ct);
            Assert.Equal((0, 5, 5, true), (replay.RevisionBefore, replay.RevisionAfter, replay.EventsReplayed, replay.GateOpen));

            await using var check = new AuthorityDbContext(new DbContextOptionsBuilder<AuthorityDbContext>().UseNpgsql(Database(Admin!, restored)).Options);
            var replayedCase = await check.Set<OrganizationOffboardingCase>().AsNoTracking().SingleAsync(c => c.OrganizationOffboardingCaseId == caseId, Ct);
            var replayedGrant = await check.Set<DataGovernanceGrant>().AsNoTracking().SingleAsync(g => g.DataGovernanceGrantId == grantId, Ct);
            Assert.Equal((OffboardingStates.Revoked, true), (replayedCase.OffboardingStateName, replayedCase.AccessRevokedOn is not null));
            Assert.Equal(DataGovernanceGrantStatuses.Revoked, replayedGrant.GrantStatusName); // approved, then revoked again by the replayed revocation
            Assert.NotNull(replayedGrant.TargetApprovedOn);
            Assert.True((await check.Set<OrganizationAuthorizationState>().AsNoTracking().SingleAsync(s => s.OrganizationId == org, Ct)).OrganizationWriteFenceEnabled);

            // C17 re-review 2 N-4: a target approval lies between the request and the database clock: backdated before the request, or
            // dated in the future, it is refused even before the expiry.
            var open = Guid.CreateVersion7();
            await ExecuteAsync(Database(Admin!, restored), $"""
                INSERT INTO authority.data_governance_grants (data_governance_grant_id, organization_id, export_intent_name, grant_scope_kind_name, target_organization_id, record_history_included,
                    grant_request_reason, requested_by_user_id, grant_requested_on, grant_expires_on, grant_status_name, grant_revision)
                VALUES ('{open:D}', '{org:D}', 'MigrationPackage', 'Organization', '{Guid.CreateVersion7():D}', FALSE, 'Migrate the organization to its new tenant', '{owner:D}', now() - interval '1 hour', now() + interval '1 hour', 'Requested', 1)
                """);
            foreach (var when in new[] { "now() - interval '2 hours'", "now() + interval '1 hour'" })
            {
                var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(Database(Admin!, restored),
                    $"UPDATE authority.data_governance_grants SET target_approved_by_user_id = '{Guid.CreateVersion7():D}', target_approved_on = {when}, grant_revision = 2 WHERE data_governance_grant_id = '{open:D}'"));
                Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
            }

            await ExecuteAsync(Database(Admin!, restored),
                $"UPDATE authority.data_governance_grants SET target_approved_by_user_id = '{Guid.CreateVersion7():D}', target_approved_on = now(), grant_revision = 2 WHERE data_governance_grant_id = '{open:D}'");
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(server, $"DROP DATABASE IF EXISTS {restored} WITH (FORCE)");
            await ExecuteAsync(server, $"DROP DATABASE IF EXISTS {live} WITH (FORCE)");
            await ExecuteAsync(server, $"DROP ROLE IF EXISTS {role}");
        }
    }
}
