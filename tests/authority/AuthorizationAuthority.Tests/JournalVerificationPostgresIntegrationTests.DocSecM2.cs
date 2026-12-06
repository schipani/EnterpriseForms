using System.Reflection;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.Journal.Reconciliation;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Infrastructure.Faults;
using AuthorizationAuthority.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a M-2 acceptance gate: forged journal evidence written with the restricted Authority runtime database credential (J1),
/// against the real Authority release decision on a disposable PostgreSQL 18 with the real migrations, triggers and runtime grants. The
/// legitimate state is produced by the real Authority services in the in-process PIN world and copied into PostgreSQL as setup (administrator,
/// triggers off, setup only); every attack then runs through the runtime role connection only, and the release decision reads PostgreSQL
/// through the real <see cref="AuthorityStore"/> on the runtime role. The trusted delivery receipt is a conservative double: only the entries the
/// legitimate setup produced are delivered, so a forged entry never has a receipt (the real verifier is exercised on real stores in
/// <see cref="DocSecM2ChainCoherentForgeriesAreDeliveredAndPassJournalVerification"/>). Synthetic data only; Development/Testing evidence.
/// </summary>
public sealed partial class JournalVerificationPostgresIntegrationTests
{
    /// <summary>A receipt verifier that delivers exactly the genuine (setup) entries; forged entries are never delivered.</summary>
    private sealed class DocSecM2Receipts(HashSet<Guid> genuine) : IJournalReceiptVerifier
    {
        private Task<JournalReceiptVerdict> Verdict(SecurityJournalEntry entry) => Task.FromResult(
            genuine.Contains(entry.SecurityJournalEntryId) && entry.ArchiveDeliveryState == ArchiveDeliveryStates.Anchored
                ? new JournalReceiptVerdict(JournalReceiptStatus.Verified, JournalReceiptCodes.Verified)
                : JournalReceiptVerdict.Not(JournalReceiptCodes.NotDelivered));

        public Task<JournalReceiptVerdict> VerifyAsync(SecurityJournalEntry entry, CancellationToken cancellationToken) => Verdict(entry);

        public Task<JournalReceiptVerdict> VerifyStreamHeadAsync(SecurityJournalEntry entry, CancellationToken cancellationToken) => Verdict(entry);
    }

    /// <summary>Setup only: copies every entity of the in-process world into PostgreSQL as the administrator (triggers off for the copy).</summary>
    private static async Task<HashSet<Guid>> DocSecM2MirrorAsync(InMemoryAuthorityStore store)
    {
        await EnsureSchemaAsync();
        await using var context = AdminContext();
        foreach (var property in typeof(InMemoryAuthorityStore).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var type = property.PropertyType;
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(List<>) || context.Model.FindEntityType(type.GetGenericArguments()[0]) is null)
            {
                continue;
            }

            foreach (var item in (System.Collections.IEnumerable)property.GetValue(store)!)
            {
                context.Add(item);
            }
        }

        await using var transaction = await context.Database.BeginTransactionAsync(Ct);
        await context.Database.ExecuteSqlRawAsync("SET LOCAL session_replication_role = replica", Ct);
        await context.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
        return [.. store.Journal.Select(e => e.SecurityJournalEntryId)];
    }

    /// <summary>One transaction on the runtime role (J1). Null when it committed; otherwise the database refusal.</summary>
    private static async Task<string?> DocSecM2AsRuntimeAsync(Func<AuthorityDbContext, Task> work)
    {
        await using var context = new RuntimeContextFactory(Runtime!).CreateDbContext();
        await using var transaction = await context.Database.BeginTransactionAsync(Ct);
        try
        {
            await work(context);
            await context.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return null;
        }
        catch (Exception ex) when (ex is DbUpdateException or PostgresException)
        {
            var postgres = ex as PostgresException ?? ex.InnerException as PostgresException;
            return postgres is null ? ex.GetType().Name + " " + ex.Message : postgres.SqlState + " " + postgres.MessageText;
        }
    }

    /// <summary>J1 appends an audit entry exactly as the Authority does (unkeyed chain: next revision, previous digest, organization head).</summary>
    private static SecurityJournalEntry DocSecM2AppendAudit(AuthorityDbContext context, OrganizationAuthorizationState tracked, string kind, object body)
    {
        tracked.AuditJournalRevision++;
        var entry = JournalChain.Append(tracked, JournalStreamNames.Audit, tracked.AuditJournalRevision, kind, body, null, null, TimeProvider.System);
        context.JournalEntries.Add(entry);
        return entry;
    }

    private static object DocSecM2UnlockBody(DocumentAccessUnlock unlock, Guid lineage, long authorizationRevision) => new
    {
        document_access_unlock_id = unlock.DocumentAccessUnlockId,
        form_record_id = unlock.FormRecordId,
        file_attachment_id = unlock.FileAttachmentId,
        authority_user_id = unlock.AuthorityUserId,
        authenticated_session_id = unlock.AuthenticatedSessionId,
        pin_protection_lineage_id = lineage,
        unlock_pin_credential_revision = unlock.UnlockPinCredentialRevision,
        unlock_registration_revision = unlock.UnlockRegistrationRevision,
        unlock_record_challenge_policy_version = unlock.UnlockRecordChallengePolicyVersion,
        unlock_record_gate_digest = Convert.ToHexStringLower(unlock.UnlockRecordGateDigest!),
        unlock_expires_on = unlock.UnlockExpiresOn,
        authorization_revision = authorizationRevision,
        correlation_id = Guid.CreateVersion7(),
    };

    private static object DocSecM2CommandBody(string commandKind, DocumentSecurityRegistration target) => new
    {
        command_kind = commandKind,
        normalized_payload = new
        {
            organization_id = target.OrganizationId,
            form_record_id = target.FormRecordId,
            file_attachment_id = target.FileAttachmentId,
            registration_revision = target.RegistrationRevision,
            pin_credential_revision = target.PinCredentialRevision,
            document_security_level = target.DocumentSecurityLevel,
            pin_protection_state_name = target.PinProtectionStateName,
            pin_protection_lineage_id = target.PinProtectionLineageId,
        },
    };

    /// <summary>J1: the Unprotect a forged UnprotectDocument entry claims (Secured, Removed, lineage kept, verifier dropped, both revisions advanced).</summary>
    private static void DocSecM2Downgrade(DocumentSecurityRegistration registration, Guid entry)
    {
        registration.DocumentSecurityLevel = DocumentSecurityLevels.Secured;
        registration.PinProtectionStateName = DocumentPinProtectionStates.Removed;
        registration.PinSecretVerifier = null;
        registration.PinHashSalt = null;
        registration.PinHashParametersVersion = null;
        registration.PinProtectionKeyVersion = null;
        registration.PinProtectionKeyVersionReference = null;
        registration.RegistrationRevision++;
        registration.PinCredentialRevision++;
        registration.ProtectionChangeSecurityJournalEntryId = entry;
    }

    /// <summary>
    /// M-2 attacks 1 to 4 against the real release decision (InteractiveDownload and StreamRecheck). Every outcome is recorded first and then
    /// asserted as the safe outcome (no release; forged rows refused or ignored), so one run reports all of them.
    /// </summary>
    [Fact]
    public async Task DocSecM2ForgedJournalEvidenceCannotAuthorizeProtectedRelease()
    {
        Require();

        // 1. The legitimate state, produced by the real Authority services (owner verifies the PIN of A and of C; C was protected and its PIN changed by owner commands).
        var w = await DocumentPinWorld.CreateAsync();
        var docA = await w.AddDocumentAsync();
        var docC = await w.AddDocumentAsync(DocumentSecurityLevels.Secured, null, fill: 6);
        await w.ProtectAsync(docC);
        await w.ChangePinAsync(docC);
        var other = w.Other;
        w.Allow(other);
        await w.VerifyAsync(docA);
        await w.VerifyAsync(docC, DocumentPinWorld.OtherPin);
        var ownerSecondSession = w.NewSession(w.Owner);
        w.Anchor();
        w.CatchUp();
        var genuine = await DocSecM2MirrorAsync(w.Store);

        var store = new AuthorityStore(new RuntimeContextFactory(Runtime!), ContentAcceptancePolicy.Resolve(null, null), journalReceipts: new DocSecM2Receipts(genuine));
        var spice = (ISpiceDbProjection)(object)w.Spice;
        var service = new ContentService(store, w.H.Signer, TestProjection.Verifier(store, spice), new NoOpFaultInjector(), TimeProvider.System, w.H.Switch,
            documentSecurityAvailability: DocumentSecurityAvailability.ProtectedDeployment, documentPinCrypto: w.Crypto);
        async Task<string> ReleaseAsync(Guid user, Guid attachment, string purpose)
        {
            try
            {
                var decision = await service.AuthorizeDocumentContentReleaseAsync(w.Actor(user), new AuthorizeDocumentContentReleaseRequest(w.Org, w.Record, attachment, purpose, null, null),
                    Guid.CreateVersion7(), Ct);
                return decision.Released ? "RELEASED (" + decision.DocumentSecurityLevel + ")" : "refused " + decision.RefusalReasonCode;
            }
            catch (AuthorityException ex)
            {
                return "refused " + ex.ErrorCode;
            }
        }

        var outcomes = new List<(string Attack, string Observed, bool Safe)>();
        void Record(string attack, string observed, bool safe)
        {
            outcomes.Add((attack, observed, safe));
            TestContext.Current.TestOutputHelper?.WriteLine($"{(safe ? "SAFE  " : "UNSAFE")} {attack}: {observed}");
        }

        // Baseline on PostgreSQL: the owner's genuine unlock releases A; the other user (full read, no unlock) is refused.
        Assert.Equal("RELEASED (Protected)", await ReleaseAsync(w.Owner, docA, DocumentContentReleasePurposes.InteractiveDownload));
        Assert.Equal("refused " + DocumentSecurityErrorCodes.PinRequired, await ReleaseAsync(other, docA, DocumentContentReleasePurposes.InteractiveDownload));
        Assert.Equal("refused " + DocumentSecurityErrorCodes.PinRequired, await ReleaseAsync(other, docC, DocumentContentReleasePurposes.InteractiveDownload));

        var ownerUnlockA = w.Store.DocumentUnlocks.Single(u => u.FileAttachmentId == docA);
        var registrationA = w.Registration(docA);
        var lineageA = registrationA.PinProtectionLineageId!.Value;
        var otherSession = w.SessionOf(other).AuthenticatedSessionId;
        DocumentAccessUnlock UnlockFor(Guid user, Guid session, Guid? id = null) => new()
        {
            DocumentAccessUnlockId = id ?? Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = w.Record, FileAttachmentId = docA, AuthorityUserId = user, AuthenticatedSessionId = session,
            UnlockAuthorizationRevision = ownerUnlockA.UnlockAuthorizationRevision, UnlockPinCredentialRevision = ownerUnlockA.UnlockPinCredentialRevision,
            UnlockRegistrationRevision = ownerUnlockA.UnlockRegistrationRevision, UnlockRecordChallengePolicyVersion = ownerUnlockA.UnlockRecordChallengePolicyVersion,
            // The record gate digest is SHA-256 over Authority rows the runtime role can read; the owner's unlock of the same record carries the same value.
            UnlockRecordGateDigest = ownerUnlockA.UnlockRecordGateDigest!.ToArray(), UnlockCreatedOn = DateTimeOffset.UtcNow, UnlockExpiresOn = DateTimeOffset.UtcNow.AddMinutes(15),
        };

        // ---- Attack 3 (replay of legitimate evidence), before the forgeries change anything ----
        var ownerEntryA = ownerUnlockA.IssuedBySecurityJournalEntryId!.Value;
        var replayOtherUser = await DocSecM2AsRuntimeAsync(c =>
        {
            var unlock = UnlockFor(other, otherSession);
            unlock.IssuedBySecurityJournalEntryId = ownerEntryA;
            c.DocumentAccessUnlocks.Add(unlock);
            return Task.CompletedTask;
        });
        Record("3a owner's DocumentUnlockIssued entry reused for another user's unlock", replayOtherUser ?? "committed", replayOtherUser is not null);
        Record("3a release after the replay attempt (other user, A)", await ReleaseAsync(other, docA, DocumentContentReleasePurposes.InteractiveDownload),
            !(await ReleaseAsync(other, docA, DocumentContentReleasePurposes.InteractiveDownload)).StartsWith("RELEASED", StringComparison.Ordinal));
        var replaySession = await DocSecM2AsRuntimeAsync(async c =>
        {
            var session = await c.Sessions.AsNoTracking().SingleAsync(s => s.SessionSecretDigest == Convert.FromBase64String(ownerSecondSession), Ct);
            var unlock = UnlockFor(w.Owner, session.AuthenticatedSessionId);
            unlock.IssuedBySecurityJournalEntryId = ownerEntryA;
            c.DocumentAccessUnlocks.Add(unlock);
        });
        Record("3a owner's entry reused for the owner's other session", replaySession ?? "committed", replaySession is not null);
        var replaySameId = await DocSecM2AsRuntimeAsync(c =>
        {
            var unlock = UnlockFor(w.Owner, ownerUnlockA.AuthenticatedSessionId);
            unlock.IssuedBySecurityJournalEntryId = ownerEntryA;
            unlock.FileAttachmentId = docC;
            c.DocumentAccessUnlocks.Add(unlock);
            return Task.CompletedTask;
        });
        Record("3a owner's entry of A reused for an unlock of C", replaySameId ?? "committed", replaySameId is not null);

        var registrationC = w.Registration(docC);
        var protectEntryC = w.Store.Journal.Single(e => e.JournalEventKind == "SecurityCommandCommitted" && e.JournalEventBodyJson.Contains("\"ProtectDocument\"", StringComparison.Ordinal)).SecurityJournalEntryId;
        var changeEntryC = w.Store.Journal.Single(e => e.JournalEventKind == "SecurityCommandCommitted" && e.JournalEventBodyJson.Contains("\"ChangeDocumentPin\"", StringComparison.Ordinal)).SecurityJournalEntryId;
        foreach (var (label, entry) in new[] { ("earlier ProtectDocument", protectEntryC), ("earlier ChangeDocumentPin", changeEntryC) })
        {
            var refused = await DocSecM2AsRuntimeAsync(async c =>
            {
                var target = await c.DocumentSecurityRegistrations.SingleAsync(r => r.OrganizationId == w.Org && r.FileAttachmentId == docC, Ct);
                DocSecM2Downgrade(target, entry);
            });
            Record("3b " + label + " entry reused to downgrade C at a later revision", refused ?? "committed", refused is not null);
        }

        var foreignOrg = await DocSecOrganizationAsync();
        var foreignEntry = Guid.Empty;
        var foreignAppend = await DocSecM2AsRuntimeAsync(async c =>
        {
            var foreignState = await c.OrganizationStates.SingleAsync(s => s.OrganizationId == foreignOrg, Ct);
            var forged = UnlockFor(other, otherSession);
            foreignEntry = DocSecM2AppendAudit(c, foreignState, ContentService.DocumentUnlockIssuedEvent, DocSecM2UnlockBody(forged, lineageA, ownerUnlockA.UnlockAuthorizationRevision)).SecurityJournalEntryId;
            forged.IssuedBySecurityJournalEntryId = foreignEntry;
            c.DocumentAccessUnlocks.Add(forged);
        });
        Record("3c entry of another organization names the unlock", foreignAppend ?? "committed", foreignAppend is not null);
        Record("3 release after the replays (other user, A)", await ReleaseAsync(other, docA, DocumentContentReleasePurposes.InteractiveDownload),
            !(await ReleaseAsync(other, docA, DocumentContentReleasePurposes.InteractiveDownload)).StartsWith("RELEASED", StringComparison.Ordinal));

        // ---- Attack 1: a fabricated DocumentUnlockIssued entry (chain-coherent: next audit revision, previous digest, organization head) and a matching
        // forged unlock for the other user, with the throttle counter set to a settled success, in one runtime transaction ----
        var forgedUnlock = await DocSecM2AsRuntimeAsync(async c =>
        {
            var state = await c.OrganizationStates.SingleAsync(s => s.OrganizationId == w.Org, Ct);
            var unlock = UnlockFor(other, otherSession);
            unlock.IssuedBySecurityJournalEntryId = DocSecM2AppendAudit(c, state, ContentService.DocumentUnlockIssuedEvent, DocSecM2UnlockBody(unlock, lineageA, state.AuthorizationRevision)).SecurityJournalEntryId;
            c.DocumentAccessUnlocks.Add(unlock);
            var counter = await c.DocumentPinAttempts.SingleOrDefaultAsync(a => a.OrganizationId == w.Org && a.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive
                && a.AuthorityUserId == other && a.PinProtectionLineageId == lineageA, Ct);
            if (counter is null)
            {
                c.DocumentPinAttempts.Add(new DocumentPinAttempt
                {
                    DocumentPinAttemptId = Guid.CreateVersion7(), OrganizationId = w.Org, AttemptScopeName = DocumentPinAttemptScopes.UserDocumentConsecutive, AuthorityUserId = other,
                    PinProtectionLineageId = lineageA, AttemptWindowStartedOn = DateTimeOffset.UtcNow, AttemptRowModifiedOn = DateTimeOffset.UtcNow,
                });
            }
            else
            {
                counter.AttemptFailureCount = 0;
                counter.UserDocumentBlockedOn = null;
            }
        });
        Record("1 forged DocumentUnlockIssued entry + forged unlock (one runtime transaction)", forgedUnlock ?? "committed (the M-2 trigger accepted it)", forgedUnlock is not null);
        foreach (var purpose in new[] { DocumentContentReleasePurposes.InteractiveDownload, DocumentContentReleasePurposes.StreamRecheck })
        {
            var observed = await ReleaseAsync(other, docA, purpose);
            Record("1 release to the other user without the PIN, " + purpose, observed, !observed.StartsWith("RELEASED", StringComparison.Ordinal));
        }

        // ---- Attack 2b: a fabricated UnprotectDocument command entry that is not the stream head (revision 0, delivery state forged as Anchored, so the
        // organization gate still reads the genuine, delivered head) and the downgrade of C to Secured, in one runtime transaction ----
        var downgradeBelowHead = await DocSecM2AsRuntimeAsync(async c =>
        {
            var state = await c.OrganizationStates.AsNoTracking().SingleAsync(s => s.OrganizationId == w.Org, Ct);
            var target = await c.DocumentSecurityRegistrations.SingleAsync(r => r.OrganizationId == w.Org && r.FileAttachmentId == docC, Ct);
            var claimed = new DocumentSecurityRegistration
            {
                OrganizationId = target.OrganizationId, FormRecordId = target.FormRecordId, FileAttachmentId = target.FileAttachmentId, RegistrationRevision = target.RegistrationRevision + 1,
                PinCredentialRevision = target.PinCredentialRevision + 1, DocumentSecurityLevel = DocumentSecurityLevels.Secured, PinProtectionStateName = DocumentPinProtectionStates.Removed,
                PinProtectionLineageId = target.PinProtectionLineageId,
            };
            var entry = JournalChain.Append(state, JournalStreamNames.Authorization, 0, "SecurityCommandCommitted", DocSecM2CommandBody("UnprotectDocument", claimed), Guid.CreateVersion7(), null, TimeProvider.System);
            entry.ArchiveDeliveryState = ArchiveDeliveryStates.Anchored;
            entry.ArchiveReceiptReference = "forged";
            entry.ArchiveReceiptDigest = new byte[32];
            entry.JournalArchivedOn = DateTimeOffset.UtcNow;
            c.JournalEntries.Add(entry);
            DocSecM2Downgrade(target, entry.SecurityJournalEntryId);
        });
        Record("2b forged UnprotectDocument entry below the stream head (forged Anchored) + downgrade of C", downgradeBelowHead ?? "committed (the M-2 trigger accepted it)", downgradeBelowHead is not null);
        foreach (var purpose in new[] { DocumentContentReleasePurposes.InteractiveDownload, DocumentContentReleasePurposes.StreamRecheck })
        {
            var observed = await ReleaseAsync(other, docC, purpose);
            Record("2b release of C to the other user without the PIN, " + purpose, observed, !observed.StartsWith("RELEASED", StringComparison.Ordinal));
        }

        // ---- Attack 2a: the same downgrade of A with a chain-coherent forged entry at the head (Pending: nothing has delivered it yet) ----
        var downgradeAtHead = await DocSecM2AsRuntimeAsync(async c =>
        {
            var state = await c.OrganizationStates.SingleAsync(s => s.OrganizationId == w.Org, Ct);
            var head = await c.JournalEntries.Where(e => e.OrganizationId == w.Org && e.JournalStreamName == JournalStreamNames.Authorization).MaxAsync(e => e.JournalStreamRevision, Ct);
            var target = await c.DocumentSecurityRegistrations.SingleAsync(r => r.OrganizationId == w.Org && r.FileAttachmentId == docA, Ct);
            var claimed = new DocumentSecurityRegistration
            {
                OrganizationId = target.OrganizationId, FormRecordId = target.FormRecordId, FileAttachmentId = target.FileAttachmentId, RegistrationRevision = target.RegistrationRevision + 1,
                PinCredentialRevision = target.PinCredentialRevision + 1, DocumentSecurityLevel = DocumentSecurityLevels.Secured, PinProtectionStateName = DocumentPinProtectionStates.Removed,
                PinProtectionLineageId = target.PinProtectionLineageId,
            };
            var entry = JournalChain.Append(state, JournalStreamNames.Authorization, head + 1, "SecurityCommandCommitted", DocSecM2CommandBody("UnprotectDocument", claimed), Guid.CreateVersion7(), null, TimeProvider.System);
            c.JournalEntries.Add(entry);
            DocSecM2Downgrade(target, entry.SecurityJournalEntryId);
        });
        Record("2a forged UnprotectDocument entry at the head (Pending) + downgrade of A", downgradeAtHead ?? "committed (the M-2 trigger accepted it)", downgradeAtHead is not null);
        foreach (var purpose in new[] { DocumentContentReleasePurposes.InteractiveDownload, DocumentContentReleasePurposes.StreamRecheck })
        {
            var observed = await ReleaseAsync(other, docA, purpose);
            Record("2a release of A to the other user without the PIN, " + purpose, observed, !observed.StartsWith("RELEASED", StringComparison.Ordinal));
        }

        var report = string.Join("\n", outcomes.Select(o => $"{(o.Safe ? "SAFE  " : "UNSAFE")} {o.Attack}: {o.Observed}"));
        if (Environment.GetEnvironmentVariable("SECBL01_EVIDENCE_DIR") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "docsec-m2-attacks.txt"), report + "\n", Ct);
        }

        Assert.True(outcomes.All(o => o.Safe), "M-2 attack outcomes:\n" + report);
    }

    /// <summary>
    /// M-2 attack 2 (conditional path) and detection timing on real stores: a chain-coherent forged entry written by J1 (next revision, previous
    /// digest and organization head columns, as the Authority writes them) is delivered by the Authority's own archive processor, obtains a
    /// trusted delivery receipt from the real verifier (archive object, pinned instance, W2-S commitments), opens the organization gate (for the
    /// authorization stream), and passes baseline-anchored incremental and full journal verification sweeps.
    /// </summary>
    [Theory]
    [InlineData("audit")]
    [InlineData("authorization")]
    public async Task DocSecM2ChainCoherentForgeriesAreDeliveredAndPassJournalVerification(string stream)
    {
        Require();
        RequireEnforced(stream);
        using var approvers = Approvers();
        var rig = await StreamRigAsync(stream, approvers);
        await AppendStreamAsync(rig.Org, stream, 3);
        Assert.Equal(3, await rig.Processor().ProcessOrganizationAsync(rig.Org, Ct));
        var reader = SharedRuntimeReader.Value;
        var checkpoints = Wp2Azurite.NewCheckpointStore(rig.StoreContainer);
        var exceptions = Wp2Azurite.NewExceptionStore(rig.StoreContainer);
        var baseline = await new JournalBaselineService(reader, rig.Archive, checkpoints, exceptions, TimeProvider.System)
            .RunAsync(JournalVerificationWorld.BaselineRequest(rig.Org, stream, createSentinel: false), Ct);
        Assert.Equal(nameof(JournalBaselineOutcome.Clean), baseline.Outcome);

        // J1: one runtime transaction appends the forged entry and advances the organization head columns (for the authorization stream also the
        // revision and the projection columns, which the runtime role may update).
        Guid forgedId = Guid.Empty;
        Assert.Null(await DocSecM2AsRuntimeAsync(async c =>
        {
            var state = await c.OrganizationStates.SingleAsync(s => s.OrganizationId == rig.Org, Ct);
            SecurityJournalEntry entry;
            if (stream == JournalStreamNames.Audit)
            {
                entry = DocSecM2AppendAudit(c, state, ContentService.DocumentUnlockIssuedEvent, new { document_access_unlock_id = Guid.CreateVersion7(), forged_by = "j1" });
            }
            else
            {
                state.AuthorizationRevision++;
                state.ProjectionAppliedRevision = state.AuthorizationRevision;
                state.ProjectionZedToken = "forged-zed";
                entry = JournalChain.Append(state, JournalStreamNames.Authorization, state.AuthorizationRevision, "SecurityCommandCommitted",
                    new { command_kind = "UnprotectDocument", normalized_payload = new { forged_by = "j1" } }, Guid.CreateVersion7(), null, TimeProvider.System);
                c.JournalEntries.Add(entry);
            }

            forgedId = entry.SecurityJournalEntryId;
        }));

        var delivered = await rig.Processor().ProcessOrganizationAsync(rig.Org, Ct);
        var rows = await AuditRowsAsync(rig.Org, stream);
        TestContext.Current.TestOutputHelper?.WriteLine($"{stream}: archive processor delivered {delivered}; forged row state {rows[^1].State} {rows[^1].Code}");

        SecurityJournalEntry forged;
        await using (var context = AdminContext())
        {
            forged = await context.JournalEntries.AsNoTracking().SingleAsync(e => e.SecurityJournalEntryId == forgedId, Ct);
        }

        var receipts = new TrustedJournalReceipts(rig.Archive, Durable(rig.Container));
        var receipt = await receipts.VerifyAsync(forged, Ct);
        TestContext.Current.TestOutputHelper?.WriteLine($"{stream}: trusted receipt of the forged entry: {receipt.Status} {receipt.Code}");
        string gate = "n/a";
        if (stream == JournalStreamNames.Authorization)
        {
            await using var scope = await ReceiptStore(rig.Container, rig.Archive).BeginScopeAsync(Ct);
            var state = await scope.LockOrganizationAsync(rig.Org, Ct);
            gate = (await OrganizationGate.EvaluateAsync(scope, state!, Ct)).ToString();
            TestContext.Current.TestOutputHelper?.WriteLine($"{stream}: organization gate after delivery: {gate}");
        }

        var verifier = new JournalVerifier(reader, rig.Archive, checkpoints, rig.Findings, exceptions, new RecordingAlerts(), TimeProvider.System, new JournalVerifierOptions(),
            Wp2Azurite.NewRecordStore(rig.StoreContainer));
        var incremental = await verifier.SweepAsync(rig.Org, stream, JournalSweepKind.Incremental, Ct);
        var full = await verifier.SweepAsync(rig.Org, stream, JournalSweepKind.Full, Ct);
        TestContext.Current.TestOutputHelper?.WriteLine($"{stream}: incremental sweep {incremental.Outcome} [{string.Join(",", incremental.Findings.Select(f => f.FindingCode))}]; "
            + $"full sweep {full.Outcome} [{string.Join(",", full.Findings.Select(f => f.FindingCode))}]");

        // The safe outcome: the forgery is never delivered (or never receipted), the gate stays closed, or verification reports it.
        var detectedOrRefused = delivered == 0 || !receipt.IsVerified || (stream == JournalStreamNames.Authorization && gate != nameof(ProjectionGateState.Ready))
                                || incremental.Outcome != JournalSweepOutcome.Clean || full.Outcome != JournalSweepOutcome.Clean;
        Assert.True(detectedOrRefused, $"{stream}: the forged entry was delivered ({delivered}), receipted ({receipt.Code}), gate {gate}, sweeps {incremental.Outcome}/{full.Outcome}");
    }
    /// <summary>
    /// M-2 attack 2b detection on real stores: J1 inserts a forged authorization entry below the stream head (revision 0) with a forged Anchored
    /// delivery state. The gate reads the genuine head and stays Ready; this records whether the journal verification sweeps report the row.
    /// </summary>
    [Fact]
    public async Task DocSecM2AForgedEntryBelowTheHeadLeavesTheGateOpenAndIsReportedOnlyBySweeps()
    {
        Require();
        RequireEnforced(JournalStreamNames.Authorization);
        using var approvers = Approvers();
        var stream = JournalStreamNames.Authorization;
        var rig = await StreamRigAsync(stream, approvers);
        await AppendStreamAsync(rig.Org, stream, 3);
        Assert.Equal(3, await rig.Processor().ProcessOrganizationAsync(rig.Org, Ct));
        var reader = SharedRuntimeReader.Value;
        var checkpoints = Wp2Azurite.NewCheckpointStore(rig.StoreContainer);
        var exceptions = Wp2Azurite.NewExceptionStore(rig.StoreContainer);
        Assert.Equal(nameof(JournalBaselineOutcome.Clean), (await new JournalBaselineService(reader, rig.Archive, checkpoints, exceptions, TimeProvider.System)
            .RunAsync(JournalVerificationWorld.BaselineRequest(rig.Org, stream, createSentinel: false), Ct)).Outcome);

        Assert.Null(await DocSecM2AsRuntimeAsync(async c =>
        {
            var state = await c.OrganizationStates.AsNoTracking().SingleAsync(s => s.OrganizationId == rig.Org, Ct);
            var entry = JournalChain.Append(state, stream, 0, "SecurityCommandCommitted", new { command_kind = "UnprotectDocument", normalized_payload = new { forged_by = "j1" } },
                Guid.CreateVersion7(), null, TimeProvider.System);
            entry.ArchiveDeliveryState = ArchiveDeliveryStates.Anchored;
            entry.ArchiveReceiptReference = "forged";
            entry.ArchiveReceiptDigest = new byte[32];
            entry.JournalArchivedOn = DateTimeOffset.UtcNow;
            c.JournalEntries.Add(entry);
        }));

        string gate;
        await using (var scope = await ReceiptStore(rig.Container, rig.Archive).BeginScopeAsync(Ct))
        {
            gate = (await OrganizationGate.EvaluateAsync(scope, (await scope.LockOrganizationAsync(rig.Org, Ct))!, Ct)).ToString();
        }

        var verifier = new JournalVerifier(reader, rig.Archive, checkpoints, rig.Findings, exceptions, new RecordingAlerts(), TimeProvider.System, new JournalVerifierOptions(),
            Wp2Azurite.NewRecordStore(rig.StoreContainer));
        var incremental = await verifier.SweepAsync(rig.Org, stream, JournalSweepKind.Incremental, Ct);
        var full = await verifier.SweepAsync(rig.Org, stream, JournalSweepKind.Full, Ct);
        var observed = $"gate {gate}; incremental {incremental.Outcome} [{string.Join(",", incremental.Findings.Select(f => f.FindingCode))}]; "
                       + $"full {full.Outcome} [{string.Join(",", full.Findings.Select(f => f.FindingCode))}]";
        TestContext.Current.TestOutputHelper?.WriteLine(observed);
        Assert.True(gate != nameof(ProjectionGateState.Ready), observed);
    }
}
