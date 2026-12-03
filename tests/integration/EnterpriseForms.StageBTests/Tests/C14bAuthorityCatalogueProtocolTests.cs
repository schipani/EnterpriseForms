using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §3.7, §11 "Authority protocol"; AC-C14b-11, AC-C14b-20, AC-C14b-25; L-AUTH AI review M-5): the
/// organization catalogue head protocol against the REAL AuthorityDb (PostgreSQL triggers, check constraints, foreign keys, jsonb, transaction
/// rollback), which the Authority unit tests replace by an in-memory store. Most tests use an "Authority-only" organization: registered by the
/// operator plane but never signed in to the business API, so the business recovery pass (which enumerates organizations with business rows)
/// never touches it and the test alone drives bootstrap, prepare, commit, finalize, abandon, block and mismatch as the business workload
/// (with the owner's delegated assertion where the route needs a user). The guard triggers are exercised by the AuthorityDb administrator
/// inside rolled-back transactions. The CM-1 crash windows and the RecoveryBlocked/operator reconciliation path use a business organization,
/// because their outcome is decided by the business worker's recovery pass (<c>CatalogueRecoveryWorker</c>, every 60 s; waits are bounded).
/// Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bAuthorityCatalogueProtocolTests(StageBFixture fixture)
{
    private static readonly TimeSpan RecoveryWait = TimeSpan.FromSeconds(200);

    /// <summary>An organization registered at the Authority only (no business sign-in): Designer is its owner, Clerk a member.</summary>
    private async Task<C14bCatalogue> AuthorityOnlyAsync(string name, JsonObject? defaultsBody = null, bool bootstrap = true)
    {
        var s = new StageBScenario(fixture, name);
        var created = await fixture.Authority.OperatorAsync(HttpMethod.Post, "/internal/v1/operator/organizations", new
        {
            organization_id = s.OrganizationId,
            organization_display_name = "Stage B " + name,
            identities = new object[]
            {
                new { authority_user_id = s.Designer.AuthorityUserId, issuer_uri = TestIdentity.Issuer, subject_identifier = s.Designer.Subject, organization_roles = new[] { "organization_owner", "designer" } },
                new { authority_user_id = s.Clerk.AuthorityUserId, issuer_uri = TestIdentity.Issuer, subject_identifier = s.Clerk.Subject, organization_roles = Array.Empty<string>() },
                new { authority_user_id = s.DesignerOnly.AuthorityUserId, issuer_uri = TestIdentity.Issuer, subject_identifier = s.DesignerOnly.Subject, organization_roles = new[] { "designer" } },
                new { authority_user_id = s.Administrator.AuthorityUserId, issuer_uri = TestIdentity.Issuer, subject_identifier = s.Administrator.Subject, organization_roles = new[] { "system_administrator" } },
            },
        });
        Assert.True(created.IsSuccess, "organization registration failed: " + created.Body);
        await s.WaitGateReadyAsync();
        var c = new C14bCatalogue(s);
        if (bootstrap)
        {
            var registered = await c.BootstrapAsync(s.OrganizationId, defaultsBody: defaultsBody);
            Assert.True(registered.IsSuccess, registered.Body);
        }

        return c;
    }

    private static JsonObject DefaultsBody(string zone = "America/Toronto", string language = "en") => new()
    {
        ["catalog_type_key"] = "ORGANIZATION_DEFAULTS",
        ["list_configurations"] = new JsonArray(),
        ["organization_defaults"] = new JsonObject
        {
            ["default_country_code"] = "CA", ["default_region_id"] = null, ["default_iana_time_zone_id"] = zone, ["default_language_code"] = language,
            ["default_date_format_preset_key"] = "iso-24h", ["default_number_format_preset_key"] = "en-ca",
        },
    };

    private static JsonObject PolicyBody(string type, params (Guid Id, string? Key, bool Enabled)[] rows) => new()
    {
        ["catalog_type_key"] = type,
        ["option_policies"] = new JsonArray(rows.Select(r => (JsonNode)new JsonObject { ["catalog_option_id"] = r.Id.ToString("D"), ["is_option_enabled"] = r.Enabled, ["catalog_option_key"] = r.Key, ["form_definition_id"] = null }).ToArray()),
    };

    private static JsonArray Expected(params (string Key, long Revision)[] heads) =>
        new(heads.Select(h => (JsonNode)new JsonObject { ["catalog_type_key"] = h.Key, ["head_revision"] = h.Revision }).ToArray());

    private static Task<HttpResult> PrepareAsync(C14bCatalogue c, Guid commandId, JsonArray expected, JsonObject[] bodies, TestUser? user = null, string kind = "OPTION_POLICY_UPDATE", string? key = null) =>
        c.AuthorityCatalogAsync("/commands", new JsonObject
        {
            ["organization_id"] = c.Org,
            ["organization_catalog_command_id"] = commandId.ToString("D"),
            ["command_kind_name"] = kind,
            ["expected_head_revisions"] = expected,
            ["candidate_bodies"] = new JsonArray(bodies.Select(b => (JsonNode)b.DeepClone()).ToArray()),
            ["change_reason"] = C14bCatalogue.ReasonText,
        }, user ?? c.S.Designer, key ?? "c14b-" + Guid.NewGuid().ToString("N"));

    private static Task<HttpResult> CommitAsync(C14bCatalogue c, Guid commandId, TestUser? user = null) =>
        c.AuthorityCatalogAsync($"/commands/{commandId:D}/commit", new { organization_id = c.S.OrganizationId }, user);

    private static Task<HttpResult> StatusAsync(C14bCatalogue c, Guid commandId) =>
        c.AuthorityCatalogAsync($"/commands/{commandId:D}/status", new { organization_id = c.S.OrganizationId });

    private static Task<HttpResult> FinalizeAsync(C14bCatalogue c, Guid commandId, string type, string digest, Guid marker, TestUser? user = null) =>
        FinalizeAsync(c, commandId, [(type, digest)], marker, user);

    private static Task<HttpResult> FinalizeAsync(C14bCatalogue c, Guid commandId, (string Type, string Digest)[] observed, Guid marker, TestUser? user = null) =>
        c.AuthorityCatalogAsync($"/commands/{commandId:D}/finalize", new { organization_id = c.S.OrganizationId, observed_digests = observed.Select(o => new { catalog_type_key = o.Type, policy_digest_hex = o.Digest }).ToArray(), finalize_marker_command_id = marker }, user);

    private static Task<HttpResult> AbandonAsync(C14bCatalogue c, Guid commandId, TestUser? user = null) =>
        c.AuthorityCatalogAsync($"/commands/{commandId:D}/abandon", new { organization_id = c.S.OrganizationId, reason_code = "STAGE_B_ABANDONED" }, user);

    private static string CandidateDigest(HttpResult command, string type) =>
        command.Root.GetProperty("moved_heads").EnumerateArray().Single(h => h.GetProperty("catalog_type_key").GetString() == type).GetProperty("candidate_policy_digest_hex").GetString()!;

    private static void AssertState(HttpResult command, string state) =>
        Assert.True(command.IsSuccess && command.Root.GetProperty("command_state_name").GetString() == state, $"expected command state {state}: {command.Body}");

    private static readonly string[] PendingCodes = ["CATALOG_COMMAND_PENDING", "CATALOG_POLICY_PENDING"];

    // ---------------------------------------------------------------- bootstrap (AC-20, CM-2)

    [Fact]
    public async Task BootstrapRegistersTheTwelveHeadsOnceOnlyForTheWorkloadAndAnUnbootstrappedOrganizationFailsClosed()
    {
        var c = await AuthorityOnlyAsync("c14b-proto-bootstrap", bootstrap: false);

        // AC-20: before bootstrap the Authority reports the organization as not bootstrapped and refuses every command (no head).
        var before = await c.AuthorityCatalogAsync("/heads", new { organization_id = c.S.OrganizationId });
        Assert.True(before.IsSuccess, before.Body);
        Assert.False(before.Root.GetProperty("bootstrapped").GetBoolean());
        var early = await PrepareAsync(c, Guid.CreateVersion7(), Expected(("TIME_ZONE", 1)), [PolicyBody("TIME_ZONE", (c.TimeZoneId("America/Vancouver"), "America/Vancouver", false))]);
        Assert.Equal("CATALOG_HEAD_MISSING", early.ErrorCode);

        // CM-2: the bootstrap is a business workload operation, never a user's.
        var asUser = await c.BootstrapAsync(c.S.OrganizationId, userAssertion: c.S.Token(c.S.Designer));
        Assert.Equal(HttpStatusCode.Forbidden, asUser.Status);
        Assert.Equal(0, c.AuthorityHeadCount());

        var first = await c.BootstrapAsync(c.S.OrganizationId);
        Assert.True(first.IsSuccess, first.Body);
        Assert.True(first.Root.GetProperty("bootstrapped").GetBoolean());
        var heads = c.Heads();
        Assert.Equal(C14bCatalogue.HeadKeys.Order(StringComparer.Ordinal), heads.Keys.Order(StringComparer.Ordinal));
        Assert.All(heads.Values, h => Assert.Equal(("Finalized", 1L, string.Empty), (h.State, h.Revision, h.Pending)));
        // The nine policy heads and the empty LIST_DEPENDENCY/OPTION_AFFINITY heads are the canonical empty set, provenance Command, registered
        // without business data; ORGANIZATION_DEFAULTS is trust-on-first-use (permitted only because this stack runs the Testing environment).
        foreach (var key in C14bCatalogue.HeadKeys.Where(k => k != "ORGANIZATION_DEFAULTS"))
        {
            Assert.Equal(("Command", "Command"), (heads[key].Provenance, heads[key].Baseline));
        }

        Assert.Equal(("TrustOnFirstUse", "TrustOnFirstUse"), (heads["ORGANIZATION_DEFAULTS"].Provenance, heads["ORGANIZATION_DEFAULTS"].Baseline));
        Assert.Equal(12, c.AuthorityCount($"SELECT count(*) FROM organization_catalog_head_revisions WHERE organization_id = '{c.Org}' AND head_revision = 1;"));
        Assert.Equal("0", c.Authority($"SELECT coalesce(jsonb_array_length(policy_body_json::jsonb -> 'OptionPolicies'), jsonb_array_length(policy_body_json::jsonb -> 'option_policies'), 0) FROM organization_catalog_head_revisions WHERE organization_id = '{c.Org}' AND catalog_type_key = 'TIME_ZONE' AND head_revision = 1;"));
        Assert.Equal(1, c.AuthorityCount($"SELECT count(*) FROM organization_catalog_commands WHERE organization_id = '{c.Org}' AND command_kind_name = 'BOOTSTRAP' AND command_state_name = 'Finalized';"));
        Assert.Equal(1, c.AuthorityJournalCount("OrganizationCatalogHeadsRegistered"));

        // Idempotent: the identical request replays without a new revision; a different body is refused (accepted only without heads).
        var replay = await c.BootstrapAsync(c.S.OrganizationId);
        Assert.True(replay.IsSuccess, replay.Body);
        var different = await c.BootstrapAsync(c.S.OrganizationId, defaultsBody: DefaultsBody());
        Assert.Equal((HttpStatusCode.Conflict, "CATALOG_ALREADY_BOOTSTRAPPED"), (different.Status, different.ErrorCode));
        Assert.Equal(12, c.AuthorityCount($"SELECT count(*) FROM organization_catalog_head_revisions WHERE organization_id = '{c.Org}';"));
        Assert.Equal(1, c.AuthorityJournalCount("OrganizationCatalogHeadsRegistered"));
    }

    // ---------------------------------------------------------------- prepare -> commit -> finalize (AC-25, AC-11 M7)

    [Fact]
    public async Task APreparedCommandIsTheOnlyPendingOneCommitsAtomicallyRoundTripsItsJournalledBodyAndFinalizesOnlyWithTheCommittedMarker()
    {
        var c = await AuthorityOnlyAsync("c14b-proto-lifecycle");
        var vancouver = c.TimeZoneId("America/Vancouver");
        var body = PolicyBody("TIME_ZONE", (vancouver, "America/Vancouver", false));
        var commandId = Guid.CreateVersion7();
        var idempotency = "c14b-" + Guid.NewGuid().ToString("N");

        var prepared = await PrepareAsync(c, commandId, Expected(("TIME_ZONE", 1)), [body], key: idempotency);
        AssertState(prepared, "Prepared");
        var candidateDigest = CandidateDigest(prepared, "TIME_ZONE");
        var head = c.Head("TIME_ZONE");
        Assert.Equal(("Finalized", 1L, commandId.ToString("D")), (head.State, head.Revision, head.Pending));

        // Idempotency: the same key and request return the same command; the same key with another body is refused.
        var again = await PrepareAsync(c, commandId, Expected(("TIME_ZONE", 1)), [body], key: idempotency);
        AssertState(again, "Prepared");
        var conflicting = await PrepareAsync(c, commandId, Expected(("TIME_ZONE", 1)), [PolicyBody("TIME_ZONE", (vancouver, "America/Vancouver", true))], key: idempotency);
        Assert.False(conflicting.IsSuccess, conflicting.Body);

        // M7: a second command on a head with a pending command is refused and never supersedes it.
        var second = await PrepareAsync(c, Guid.CreateVersion7(), Expected(("TIME_ZONE", 1)), [PolicyBody("TIME_ZONE", (c.TimeZoneId("America/Edmonton"), "America/Edmonton", false))]);
        Assert.Contains(second.ErrorCode ?? string.Empty, PendingCodes);
        Assert.Equal(commandId.ToString("D"), c.Head("TIME_ZONE").Pending);
        Assert.Equal("Prepared", c.CommandState(commandId));

        // The commit point: the head advances by one revision to the Authority-computed digest; the previous digest is kept (CM-1).
        var committed = await CommitAsync(c, commandId, c.S.Designer);
        AssertState(committed, "Committed");
        head = c.Head("TIME_ZONE");
        Assert.Equal(("Committed", 2L, commandId.ToString("D"), candidateDigest), (head.State, head.Revision, head.CommittedCommand, head.Digest));
        Assert.NotEqual(string.Empty, head.PreviousDigest);
        Assert.NotEqual(head.Digest, head.PreviousDigest);
        AssertState(await CommitAsync(c, commandId, c.S.Designer), "Committed"); // idempotent
        Assert.Contains((await PrepareAsync(c, Guid.CreateVersion7(), Expected(("TIME_ZONE", 2)), [PolicyBody("TIME_ZONE")])).ErrorCode ?? string.Empty, PendingCodes);

        // jsonb round trip: the journalled body is the body sent, byte-for-byte in meaning, and the revision row is immutable evidence.
        var journalled = await c.AuthorityCatalogAsync("/head-body", new { organization_id = c.S.OrganizationId, catalog_type_key = "TIME_ZONE" });
        Assert.True(journalled.IsSuccess, journalled.Body);
        Assert.Equal(2, journalled.Root.GetProperty("head_revision").GetInt64());
        Assert.Equal(candidateDigest, journalled.Root.GetProperty("policy_digest_hex").GetString());
        var row = Assert.Single(journalled.Root.GetProperty("body").GetProperty("option_policies").EnumerateArray());
        Assert.Equal((vancouver, false, "America/Vancouver"), (row.GetProperty("catalog_option_id").GetGuid(), row.GetProperty("is_option_enabled").GetBoolean(), row.GetProperty("catalog_option_key").GetString()));
        Assert.Equal(candidateDigest, c.Authority($"SELECT encode(policy_digest, 'hex') FROM organization_catalog_head_revisions WHERE organization_id = '{c.Org}' AND catalog_type_key = 'TIME_ZONE' AND head_revision = 2;"));
        Assert.Contains(vancouver.ToString("D"), c.Authority($"SELECT policy_body_json::text FROM organization_catalog_head_revisions WHERE organization_id = '{c.Org}' AND catalog_type_key = 'TIME_ZONE' AND head_revision = 2;"), StringComparison.Ordinal);

        // Finalize is a workload outcome; a wrong marker or a wrong observed digest changes nothing (review M-2, m-5).
        Assert.Equal(HttpStatusCode.Forbidden, (await FinalizeAsync(c, commandId, "TIME_ZONE", candidateDigest, commandId, c.S.Designer)).Status);
        Assert.False((await FinalizeAsync(c, commandId, "TIME_ZONE", candidateDigest, Guid.CreateVersion7())).IsSuccess);
        var wrongDigest = await FinalizeAsync(c, commandId, "TIME_ZONE", new string('0', 64), commandId);
        Assert.Equal((HttpStatusCode.Conflict, "CATALOG_SWITCH_UNVERIFIED"), (wrongDigest.Status, wrongDigest.ErrorCode));
        Assert.Equal("Committed", c.Head("TIME_ZONE").State);

        var finalized = await FinalizeAsync(c, commandId, "TIME_ZONE", candidateDigest, commandId);
        AssertState(finalized, "Finalized");
        head = c.Head("TIME_ZONE");
        Assert.Equal(("Finalized", 2L, string.Empty, candidateDigest), (head.State, head.Revision, head.Pending, head.Digest));
        AssertState(await StatusAsync(c, commandId), "Finalized");
        Assert.Equal(1, c.AuthorityJournalCount("OrganizationCatalogCommandPrepared"));
        Assert.Equal(1, c.AuthorityJournalCount("OrganizationCatalogCommandCommitted"));
        Assert.Equal(1, c.AuthorityJournalCount("OrganizationCatalogCommandFinalized"));

        // A finalized command is final: it can be neither abandoned nor finalized into another state.
        Assert.False((await AbandonAsync(c, commandId)).IsSuccess);
        Assert.Equal("Finalized", c.CommandState(commandId));
    }

    // ---------------------------------------------------------------- multi-head CAS and invariants (M6, AC-11)

    [Fact]
    public async Task MultiHeadCompareAndSetRefusesStaleValidatedHeadsAndTheDefaultAndFallbackInvariantsHoldAcrossHeads()
    {
        var c = await AuthorityOnlyAsync("c14b-proto-cas", defaultsBody: DefaultsBody());
        var toronto = c.TimeZoneId("America/Toronto");
        var winnipeg = c.TimeZoneId("America/Winnipeg");

        // The configured default zone cannot be disabled alone (cross-head invariant over the Authority's ORGANIZATION_DEFAULTS body).
        var alone = await PrepareAsync(c, Guid.CreateVersion7(), Expected(("TIME_ZONE", 1), ("ORGANIZATION_DEFAULTS", 1)), [PolicyBody("TIME_ZONE", (toronto, "America/Toronto", false))]);
        Assert.Equal("ORGANIZATION_DEFAULT_DISABLED", alone.ErrorCode);
        // English, the translation fallback, can never be disabled.
        var english = await PrepareAsync(c, Guid.CreateVersion7(), Expected(("LANGUAGE", 1), ("ORGANIZATION_DEFAULTS", 1)), [PolicyBody("LANGUAGE", (c.LanguageId("en"), "en", false))]);
        Assert.Equal("CATALOG_FALLBACK_LANGUAGE_REQUIRED", english.ErrorCode);
        Assert.All(c.Heads().Values, h => Assert.Equal((1L, string.Empty), (h.Revision, h.Pending)));

        // One command moves two heads atomically: the default moves to Winnipeg and Toronto is disabled.
        var both = Guid.CreateVersion7();
        var prepared = await PrepareAsync(c, both, Expected(("TIME_ZONE", 1), ("ORGANIZATION_DEFAULTS", 1)), [PolicyBody("TIME_ZONE", (toronto, "America/Toronto", false)), DefaultsBody(zone: "America/Winnipeg")]);
        AssertState(prepared, "Prepared");
        Assert.Equal(2, prepared.Root.GetProperty("moved_heads").GetArrayLength());
        AssertState(await CommitAsync(c, both, c.S.Designer), "Committed");
        var heads = c.Heads();
        Assert.Equal(("Committed", 2L), (heads["TIME_ZONE"].State, heads["TIME_ZONE"].Revision));
        Assert.Equal(("Committed", 2L), (heads["ORGANIZATION_DEFAULTS"].State, heads["ORGANIZATION_DEFAULTS"].Revision));
        Assert.Equal(both.ToString("D"), heads["ORGANIZATION_DEFAULTS"].CommittedCommand);
        AssertState(await FinalizeAsync(c, both, [("TIME_ZONE", CandidateDigest(prepared, "TIME_ZONE")), ("ORGANIZATION_DEFAULTS", CandidateDigest(prepared, "ORGANIZATION_DEFAULTS"))], both), "Finalized");
        Assert.True(c.Heads().Values.All(h => h.State == "Finalized"), "both heads finalized");

        // A stale MOVED head and a stale VALIDATED-but-unmoved head are both refused (M6); nothing moves.
        var staleMoved = await PrepareAsync(c, Guid.CreateVersion7(), Expected(("TIME_ZONE", 1)), [PolicyBody("TIME_ZONE", (toronto, "America/Toronto", false), (winnipeg, "America/Winnipeg", true))]);
        Assert.Equal("CATALOG_HEAD_REVISION_STALE", staleMoved.ErrorCode);
        var staleValidated = await PrepareAsync(c, Guid.CreateVersion7(), Expected(("DATE_FORMAT", 1), ("ORGANIZATION_DEFAULTS", 1)), [PolicyBody("DATE_FORMAT", (c.DatePresetId("mdy-12h"), "mdy-12h", false))]);
        Assert.Equal("CATALOG_HEAD_REVISION_STALE", staleValidated.ErrorCode);
        // Now that Winnipeg is the default, disabling it while re-enabling Toronto is still refused.
        var newDefault = await PrepareAsync(c, Guid.CreateVersion7(), Expected(("TIME_ZONE", 2), ("ORGANIZATION_DEFAULTS", 2)), [PolicyBody("TIME_ZONE", (toronto, "America/Toronto", true), (winnipeg, "America/Winnipeg", false))]);
        Assert.Equal("ORGANIZATION_DEFAULT_DISABLED", newDefault.ErrorCode);
        Assert.Equal(("TIME_ZONE", 2L, "ORGANIZATION_DEFAULTS", 2L), ("TIME_ZONE", c.Head("TIME_ZONE").Revision, "ORGANIZATION_DEFAULTS", c.Head("ORGANIZATION_DEFAULTS").Revision));
    }

    // ---------------------------------------------------------------- abandonment and authorization of outcomes

    [Fact]
    public async Task OnlyAPreparedCommandCanBeAbandonedOutcomesAreWorkloadOnlyAndNonOwnersCannotPrepare()
    {
        var c = await AuthorityOnlyAsync("c14b-proto-abandon");
        var edmonton = c.TimeZoneId("America/Edmonton");
        var body = PolicyBody("TIME_ZONE", (edmonton, "America/Edmonton", false));

        // AC-15: a member, a designer and a system administrator cannot prepare a catalogue command (Authority permission), and it is journalled.
        foreach (var user in new[] { c.S.Clerk, c.S.DesignerOnly, c.S.Administrator })
        {
            var refused = await PrepareAsync(c, Guid.CreateVersion7(), Expected(("TIME_ZONE", 1)), [body], user);
            Assert.True(refused.Status == HttpStatusCode.Forbidden && refused.ErrorCode == "CATALOG_PERMISSION_REQUIRED", user.DisplayName + ": " + refused.Body);
        }

        Assert.True(c.AuthorityJournalCount("OrganizationCatalogCommandRejected") >= 3);
        Assert.Equal(string.Empty, c.Head("TIME_ZONE").Pending);

        var commandId = Guid.CreateVersion7();
        AssertState(await PrepareAsync(c, commandId, Expected(("TIME_ZONE", 1)), [body]), "Prepared");
        Assert.Equal(HttpStatusCode.Forbidden, (await AbandonAsync(c, commandId, c.S.Designer)).Status); // review M-2
        AssertState(await AbandonAsync(c, commandId), "Abandoned");
        AssertState(await AbandonAsync(c, commandId), "Abandoned"); // idempotent
        var head = c.Head("TIME_ZONE");
        Assert.Equal((1L, string.Empty, "Finalized"), (head.Revision, head.Pending, head.State));
        var late = await CommitAsync(c, commandId, c.S.Designer);
        Assert.False(late.IsSuccess, late.Body);
        Assert.Equal("Abandoned", c.CommandState(commandId));
        Assert.Equal(1, c.AuthorityJournalCount("OrganizationCatalogCommandAbandoned"));

        // A committed command is never abandoned (a committed change is never undone; a correction is a new command).
        var committedId = Guid.CreateVersion7();
        AssertState(await PrepareAsync(c, committedId, Expected(("TIME_ZONE", 1)), [body]), "Prepared");
        AssertState(await CommitAsync(c, committedId, c.S.Designer), "Committed");
        var refusedAbandon = await AbandonAsync(c, committedId);
        Assert.Equal((HttpStatusCode.Conflict, "CATALOG_COMMAND_STATE_INVALID"), (refusedAbandon.Status, refusedAbandon.ErrorCode));
        Assert.Equal("Committed", c.CommandState(committedId));

        // Mismatch reports are workload-only and need the observed digest; reporting the committed digest is not a mismatch (review M-2 b).
        var digest = c.Head("TIME_ZONE").Digest;
        var asMember = await c.AuthorityCatalogAsync("/mismatches", new { organization_id = c.S.OrganizationId, catalog_type_key = "TIME_ZONE", observed_head_revision = 2, observed_policy_digest_hex = new string('1', 64), reason_code = "STAGE_B" }, c.S.Clerk);
        Assert.Equal(HttpStatusCode.Forbidden, asMember.Status);
        var notAMismatch = await c.AuthorityCatalogAsync("/mismatches", new { organization_id = c.S.OrganizationId, catalog_type_key = "TIME_ZONE", observed_head_revision = 2, observed_policy_digest_hex = digest, reason_code = "STAGE_B" });
        Assert.True(notAMismatch.IsSuccess, notAMismatch.Body);
        Assert.Equal("Committed", c.Head("TIME_ZONE").State);
        Assert.Equal(0, c.AuthorityJournalCount("OrganizationCatalogRecoveryBlocked"));

        // A real mismatch (neither committed nor previous digest) blocks the head; RecoveryBlocked is terminal for business outcomes.
        var mismatch = await c.AuthorityCatalogAsync("/mismatches", new { organization_id = c.S.OrganizationId, catalog_type_key = "TIME_ZONE", observed_head_revision = 2, observed_policy_digest_hex = new string('1', 64), reason_code = "STAGE_B" });
        Assert.True(mismatch.IsSuccess, mismatch.Body);
        Assert.Equal("RecoveryBlocked", c.Head("TIME_ZONE").State);
        Assert.Equal(1, c.AuthorityJournalCount("OrganizationCatalogRecoveryBlocked"));
        Assert.False((await FinalizeAsync(c, committedId, "TIME_ZONE", digest, committedId)).IsSuccess);
        Assert.Equal("RecoveryBlocked", c.Head("TIME_ZONE").State);
        var blockedPrepare = await PrepareAsync(c, Guid.CreateVersion7(), Expected(("TIME_ZONE", 2)), [PolicyBody("TIME_ZONE")]);
        Assert.Equal("CATALOG_RECOVERY_BLOCKED", blockedPrepare.ErrorCode);
    }

    // ---------------------------------------------------------------- database guards (M-5)

    [Fact]
    public async Task TheAuthorityDatabaseGuardsRefuseIllegalStateMovesImmutableColumnsAndDeletesEvenForItsAdministrator()
    {
        var c = await AuthorityOnlyAsync("c14b-proto-guards");
        var commandId = Guid.CreateVersion7();
        var prepared = await PrepareAsync(c, commandId, Expected(("TIME_ZONE", 1)), [PolicyBody("TIME_ZONE", (c.TimeZoneId("America/Halifax"), "America/Halifax", false))]);
        AssertState(prepared, "Prepared");
        var head = $"organization_id = '{c.Org}' AND catalog_type_key = 'TIME_ZONE'";
        var other = $"organization_id = '{c.Org}' AND catalog_type_key = 'COUNTRY'";
        var bootstrapCommand = c.Authority($"SELECT organization_catalog_command_id FROM organization_catalog_commands WHERE organization_id = '{c.Org}' AND command_kind_name = 'BOOTSTRAP';");

        void Refused(string sql, string expected)
        {
            var output = c.AuthorityAdministratorRolledBack(sql);
            Assert.True(output.Contains(expected, StringComparison.Ordinal), $"expected refusal '{expected}' for: {sql}\n{output}");
        }

        // Heads: never deleted; identity and baseline provenance immutable; revisions never decrease; no superseding of a pending command.
        Refused($"DELETE FROM organization_catalog_heads WHERE {head};", "never deleted");
        Refused($"UPDATE organization_catalog_heads SET baseline_provenance_name = 'Attested' WHERE {head};", "immutable");
        Refused($"UPDATE organization_catalog_heads SET head_revision = 0 WHERE {other};", "never decreases");
        Refused($"UPDATE organization_catalog_heads SET committed_policy_digest = decode(repeat('ab', 32), 'hex') WHERE {other};", "changes only with its revision");
        Refused($"UPDATE organization_catalog_heads SET pending_catalog_command_id = '{bootstrapCommand}' WHERE {head};", "never superseded");
        Refused($"UPDATE organization_catalog_heads SET head_revision = head_revision + 5, head_state_name = 'Committed', previous_policy_digest = committed_policy_digest WHERE {other};", "advances by one revision");
        // Journalled bodies are immutable and never deleted.
        Refused($"UPDATE organization_catalog_head_revisions SET policy_body_json = '{{}}'::jsonb WHERE {head} AND head_revision = 1;", "immutable");
        Refused($"DELETE FROM organization_catalog_head_revisions WHERE {head};", "immutable");
        // Commands: never deleted; final states are final; Prepared can only become Committed or Abandoned; a prepared body is immutable.
        Refused($"DELETE FROM organization_catalog_commands WHERE organization_catalog_command_id = '{commandId:D}';", "never deleted");
        Refused($"UPDATE organization_catalog_commands SET command_state_name = 'Finalized', command_resolved_on = now(), command_committed_on = now() WHERE organization_catalog_command_id = '{commandId:D}';", "cannot become");
        Refused($"UPDATE organization_catalog_commands SET command_state_name = 'Prepared', command_resolved_on = NULL WHERE organization_catalog_command_id = '{bootstrapCommand}';", "is final");
        Refused($"UPDATE organization_catalog_commands SET validated_head_revisions_json = '[]'::jsonb WHERE organization_catalog_command_id = '{commandId:D}';", "immutable");
        // Check constraints close the key, state and provenance sets.
        Refused($"UPDATE organization_catalog_heads SET head_provenance_name = 'Guessed' WHERE {other};", "changes only with its revision");
        Refused($"UPDATE organization_catalog_heads SET head_state_name = 'Prepared' WHERE {other};", "ck_organization_catalog_head");

        // The Authority runtime role can neither delete nor truncate heads, revisions or commands.
        foreach (var table in new[] { "organization_catalog_heads", "organization_catalog_head_revisions", "organization_catalog_commands" })
        {
            Assert.Contains("permission denied", c.AuthorityRuntimeSql($"DELETE FROM {table} WHERE organization_id = '{c.Org}';"), StringComparison.Ordinal);
        }

        // Guard functions: fixed search_path, not SECURITY DEFINER, no EXECUTE for PUBLIC. (Joined with '|': the search_path setting
        // "pg_catalog, pg_temp" and an ACL with several grantees both contain commas.)
        var functions = c.Authority("SELECT string_agg(proname || ':' || prosecdef || ':' || coalesce(array_to_string(proconfig, ';'), '') || ':' || coalesce(proacl::text, ''), '|' ORDER BY proname) FROM pg_proc WHERE proname IN ('guard_organization_catalog_head', 'guard_organization_catalog_head_revision', 'guard_organization_catalog_command', 'guard_content_operation_catalog_fence');");
        Assert.Equal(4, functions.Split('|').Length);
        Assert.All(functions.Split('|'), f =>
        {
            Assert.Contains(":false:", f, StringComparison.Ordinal);
            Assert.Contains("search_path=pg_catalog, pg_temp", f, StringComparison.Ordinal);
            var acl = f[(f.LastIndexOf(':') + 1)..];
            Assert.NotEqual(string.Empty, acl); // NULL would mean the default PUBLIC EXECUTE
            Assert.DoesNotContain("{=X", acl, StringComparison.Ordinal);
            Assert.DoesNotContain(",=X", acl, StringComparison.Ordinal);
        });

        // The state is unchanged by every refused statement.
        Assert.Equal(("Finalized", 1L, commandId.ToString("D")), (c.Head("TIME_ZONE").State, c.Head("TIME_ZONE").Revision, c.Head("TIME_ZONE").Pending));
        Assert.Equal("Prepared", c.CommandState(commandId));
    }

    [Fact]
    public async Task TheCatalogueFenceOfAContentOperationIsImmutableAndNamesTheValidatedHeads()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-proto-fence", workspace: true);
        var record = await c.S.CreateAccusedAsync(c.S.Clerk);
        var operation = AuthorityOracle.Head(fixture.Stack, record).OperationId!.Value;

        // The record content commit carried the catalogue revisions its option validation used (fence set of §3.7.3: FIELD_OPTION, LIST_OPTION).
        var fence = c.Authority($"SELECT coalesce(catalog_policy_fence_json::text, '') FROM content_change_operations WHERE content_change_operation_id = '{operation:D}';");
        Assert.Contains("FIELD_OPTION", fence, StringComparison.Ordinal);
        Assert.Contains("LIST_OPTION", fence, StringComparison.Ordinal);
        Assert.DoesNotContain("OPTION_AFFINITY", fence, StringComparison.Ordinal);

        var output = c.AuthorityAdministratorRolledBack($"UPDATE content_change_operations SET catalog_policy_fence_json = '[]'::jsonb WHERE content_change_operation_id = '{operation:D}';");
        Assert.Contains("fence of a content operation is immutable", output, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- CM-1 crash windows and recovery (AC-25)

    /// <summary>Prepares and commits a TIME_ZONE command at the Authority (as the business would) without any business switch; returns it.</summary>
    private static async Task<(Guid Command, Guid Zone, string Digest)> CommitWithoutSwitchAsync(C14bCatalogue c, string zone)
    {
        var zoneId = c.TimeZoneId(zone);
        var revision = c.Head("TIME_ZONE").Revision;
        var commandId = Guid.CreateVersion7();
        var prepared = await PrepareAsync(c, commandId, Expected(("TIME_ZONE", revision)), [PolicyBody("TIME_ZONE", (zoneId, zone, false))]);
        AssertState(prepared, "Prepared");
        return (commandId, zoneId, CandidateDigest(prepared, "TIME_ZONE"));
    }

    /// <summary>The business change record and the policy row a business switch would have written, in the given states (hostile-free insert).</summary>
    private static void InsertBusinessChange(C14bCatalogue c, Guid commandId, Guid zoneId, string changeState, string rowState)
    {
        var resolved = changeState == "Staged" ? "NULL" : "now()";
        var rowResolved = rowState == "Staged" ? "NULL" : "now()";
        const string Entries = "[{\"catalogTypeKey\":\"TIME_ZONE\"}]";
        c.Business($"""
            INSERT INTO organization_catalog_changes (organization_catalog_change_id, tenant_id, catalog_change_kind_name, candidate_head_entries_json, idempotency_key_digest, change_reason_text, change_state_name, authority_security_command_id, change_staged_on, change_staged_by_user_id, change_resolved_on, change_resolved_by_user_id)
            VALUES ('{commandId:D}', '{c.Org}', 'OptionPolicies', '{Entries}'::jsonb, '{new string('a', 64)}', 'C14b Stage B', '{changeState}', NULL, now(), '{c.S.Designer.AuthorityUserId:D}', {resolved}, NULL);
            INSERT INTO organization_catalog_option_policies (organization_catalog_option_policy_id, tenant_id, catalog_type_key, time_zone_catalog_id, is_option_enabled, policy_reason_text, policy_revision, policy_modified_on, policy_modified_by_user_id, row_version_state_name, staged_by_organization_catalog_change_id, retired_by_organization_catalog_change_id, row_version_resolved_on)
            VALUES ('{Guid.CreateVersion7():D}', '{c.Org}', 'TIME_ZONE', '{zoneId:D}', false, 'C14b Stage B', 1, now(), '{c.S.Designer.AuthorityUserId:D}', '{rowState}', '{commandId:D}', NULL, {rowResolved});
            """);
    }

    [Fact]
    public async Task ACrashBetweenTheSwitchAndFinalizeIsFinalizedByRecoveryFromTheSwitchedRowsWithoutAnIncident()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-proto-cm1");
        var incidents = c.BusinessIncidentCount();
        var (commandId, zoneId, digest) = await CommitWithoutSwitchAsync(c, "America/Regina");
        // The business staged and switched (marker written) and then crashed before finalize: the head is Committed, the rows are switched.
        InsertBusinessChange(c, commandId, zoneId, "Registered", "Effective");
        AssertState(await CommitAsync(c, commandId, c.S.Designer), "Committed");
        Assert.Equal(("Committed", digest), (c.Head("TIME_ZONE").State, c.Head("TIME_ZONE").Digest));

        // CM-1: the marker names the committed command, so readers verify against the COMMITTED digest and serve the new state.
        var zones = await c.LookupKeysAsync(c.S.Clerk, "catalog/time-zones");
        Assert.DoesNotContain("America/Regina", zones);
        Assert.Contains("America/Toronto", zones);

        // Recovery finalizes from the switched rows without operator action, no incident and no RecoveryBlocked.
        await C14bCatalogue.WaitAsync(() => c.CommandState(commandId) == "Finalized", RecoveryWait, "recovery to finalize the switched command");
        Assert.Equal("Finalized", c.Head("TIME_ZONE").State);
        Assert.Equal(digest, c.Head("TIME_ZONE").Digest);
        Assert.Equal(incidents, c.BusinessIncidentCount());
        Assert.Equal(0, c.AuthorityJournalCount("OrganizationCatalogRecoveryBlocked"));
        Assert.DoesNotContain("America/Regina", await c.LookupKeysAsync(c.S.Clerk, "catalog/time-zones"));
    }

    [Fact]
    public async Task ACrashBetweenTheCommitAndTheSwitchServesTheLastFinalizedStateUntilRecoverySwitchesTheStagedRows()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-proto-cm1-staged");
        var (commandId, zoneId, digest) = await CommitWithoutSwitchAsync(c, "America/Whitehorse");
        InsertBusinessChange(c, commandId, zoneId, "Staged", "Staged");
        AssertState(await CommitAsync(c, commandId, c.S.Designer), "Committed");

        // No marker: readers verify against the PREVIOUS digest and serve the last finalized state (staged rows invisible).
        Assert.Contains("America/Whitehorse", await c.LookupKeysAsync(c.S.Clerk, "catalog/time-zones"));

        await C14bCatalogue.WaitAsync(() => c.CommandState(commandId) == "Finalized", RecoveryWait, "recovery to switch and finalize the staged command");
        Assert.Equal(("Finalized", digest), (c.Head("TIME_ZONE").State, c.Head("TIME_ZONE").Digest));
        Assert.Equal("Registered", c.Business($"SELECT change_state_name FROM organization_catalog_changes WHERE organization_catalog_change_id = '{commandId:D}';"));
        Assert.DoesNotContain("America/Whitehorse", await c.LookupKeysAsync(c.S.Clerk, "catalog/time-zones"));
        Assert.Equal(0, c.AuthorityJournalCount("OrganizationCatalogRecoveryBlocked"));
    }

    [Fact]
    public async Task AForgedFinalizeMarkerFailsClosedAndIsNeverServedAsTheCommittedState()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-proto-forged-marker");
        var (commandId, zoneId, _) = await CommitWithoutSwitchAsync(c, "America/Iqaluit");
        // Staged rows, but a hostile administrator writes a marker claiming the switch happened (rows not switched).
        InsertBusinessChange(c, commandId, zoneId, "Registered", "Staged");
        AssertState(await CommitAsync(c, commandId, c.S.Designer), "Committed");
        var incidents = c.BusinessIncidentCount();

        // The marker selects the committed digest; the visible rows do not reproduce it: the type fails closed, never a silent fallback.
        var lookup = await c.LookupAsync(c.S.Clerk, "catalog/time-zones");
        C14bCatalogue.AssertRefused(lookup, HttpStatusCode.ServiceUnavailable, "CATALOG_INTEGRITY_UNVERIFIED");
        Assert.True(c.BusinessIncidentCount() > incidents, "the mismatch is recorded in the business triage store");
        // Other catalogue types stay available (failure is scoped to the affected type).
        Assert.True((await c.LookupAsync(c.S.Clerk, "catalog/languages")).IsSuccess);
    }

    /// <summary>
    /// C14b PD-1 follow-up (AC-02): a committed command whose staged candidate does not verify is blocked at the switch (SWITCH_UNVERIFIED).
    /// Once the Authority confirms the block, the business tombstones the command's Staged row (Abandoned, never deleted) and releases the
    /// retirement mark it set on an Effective row, so the dual-approved operator reconciliation can rebuild the SAME rows — a staged row with
    /// the natural key of the tombstoned one (<c>uq_organization_catalog_option_policies_staged</c>) and the retirement of the row the blocked
    /// command had marked — and the head ends Finalized on the Authority's journalled body.
    /// </summary>
    [Fact]
    public async Task ABlockedCommandReleasesItsRowsSoTheOperatorReconciliationRebuildOfTheSameRowsFinalizes()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-proto-release");
        var regina = c.TimeZoneId("America/Regina");
        Assert.True((await c.SetPoliciesAsync("TIME_ZONE", (regina, false))).IsSuccess);
        var (commandId, moncton, digest) = await CommitWithoutSwitchAsync(c, "America/Moncton");
        // The business change of that command: the Regina row it replaces is marked retired, and its staged Moncton row was rewritten (enabled
        // instead of disabled), so neither the staged candidate nor the current rows reproduce the committed digest.
        const string Entries = "[{\"catalogTypeKey\":\"TIME_ZONE\"}]";
        c.Business($"""
            INSERT INTO organization_catalog_changes (organization_catalog_change_id, tenant_id, catalog_change_kind_name, candidate_head_entries_json, idempotency_key_digest, change_reason_text, change_state_name, change_staged_on, change_staged_by_user_id)
            VALUES ('{commandId:D}', '{c.Org}', 'OptionPolicies', '{Entries}'::jsonb, '{new string('b', 64)}', 'C14b Stage B', 'Staged', now(), '{c.S.Designer.AuthorityUserId:D}');
            INSERT INTO organization_catalog_option_policies (organization_catalog_option_policy_id, tenant_id, catalog_type_key, time_zone_catalog_id, is_option_enabled, policy_reason_text, policy_revision, policy_modified_on, policy_modified_by_user_id, row_version_state_name, staged_by_organization_catalog_change_id)
            VALUES ('{Guid.CreateVersion7():D}', '{c.Org}', 'TIME_ZONE', '{moncton:D}', true, 'C14b Stage B', 1, now(), '{c.S.Designer.AuthorityUserId:D}', 'Staged', '{commandId:D}');
            UPDATE organization_catalog_option_policies SET retired_by_organization_catalog_change_id = '{commandId:D}'
            WHERE tenant_id = '{c.Org}' AND time_zone_catalog_id = '{regina:D}' AND row_version_state_name = 'Effective';
            """);
        AssertState(await CommitAsync(c, commandId, c.S.Designer), "Committed");

        // Recovery switches, finds the mismatch and blocks; on the confirmed block the rows are released.
        await C14bCatalogue.WaitAsync(() => c.CommandState(commandId) == "RecoveryBlocked", RecoveryWait, "recovery to block the unverifiable staged candidate");
        await C14bCatalogue.WaitAsync(() => c.Business($"SELECT change_state_name FROM organization_catalog_changes WHERE organization_catalog_change_id = '{commandId:D}';") == "RecoveryBlocked",
            RecoveryWait, "the business change to be marked RecoveryBlocked");
        Assert.Equal("Abandoned", c.Business($"SELECT row_version_state_name FROM organization_catalog_option_policies WHERE staged_by_organization_catalog_change_id = '{commandId:D}';"));
        Assert.Equal(0, c.BusinessCount($"SELECT count(*) FROM organization_catalog_option_policies WHERE retired_by_organization_catalog_change_id = '{commandId:D}';"));
        Assert.Equal(1, c.BusinessCount($"SELECT count(*) FROM organization_catalog_option_policies WHERE tenant_id = '{c.Org}' AND time_zone_catalog_id = '{regina:D}' AND row_version_state_name = 'Effective';"));
        C14bCatalogue.AssertRefused(await c.LookupAsync(c.S.Clerk, "catalog/time-zones"), HttpStatusCode.ServiceUnavailable, "CATALOG_INTEGRITY_UNVERIFIED");

        // The dual-approved operator reconciliation re-registers the committed body (Moncton disabled; Regina no longer disabled).
        var operationId = Guid.CreateVersion7();
        var path = $"/internal/v1/operator/organizations/{c.S.OrganizationId:D}/catalog-heads/reconciliation";
        object Request(bool dryRun, string[]? approvals = null) => new { operation_id = operationId, confirm_organization_id = c.S.OrganizationId, catalog_type_key = "TIME_ZONE", justification = "C14b Stage B blocked staged candidate", incident_reference = "STAGE-B-C14B-PD1", dry_run = dryRun, approvals };
        var preview = await fixture.Authority.OperatorAsync(HttpMethod.Post, path, Request(true));
        Assert.True(preview.IsSuccess && preview.Root.GetProperty("eligible").GetBoolean(), preview.Body);
        Assert.Equal(digest, preview.Root.GetProperty("committed_policy_digest_hex").GetString());
        var shim = JsonDocument.Parse(new JsonObject
        {
            ["approval_statement_sha256"] = preview.Root.GetProperty("approval_statement_sha256").GetString(),
            ["operation_id"] = operationId.ToString("D"),
            ["operation_kind"] = preview.Root.GetProperty("operation_kind").GetString(),
            ["organization_id"] = c.Org,
            ["target"] = new JsonObject { ["authority_user_id"] = Guid.Empty.ToString("D") },
        }.ToJsonString()).RootElement;
        var reconciled = await fixture.Authority.OperatorAsync(HttpMethod.Post, path, Request(false, [TestIdentity.OperatorApproval(shim, "test-synthetic-approver-1"), TestIdentity.OperatorApproval(shim, "test-synthetic-approver-2")]));
        Assert.True(reconciled.IsSuccess, reconciled.Body);

        // The rebuild stages Moncton again (same natural key as the tombstoned row) and retires the Regina row (mark released): Finalized.
        await C14bCatalogue.WaitAsync(() => c.Head("TIME_ZONE").State == "Finalized", RecoveryWait, "the business to rebuild and finalize the reconciled head");
        Assert.Equal(digest, c.Head("TIME_ZONE").Digest);
        Assert.True(c.AuthorityJournalCount("OrganizationCatalogRecoveryBlocked") >= 1);
        var zones = await c.LookupKeysAsync(c.S.Clerk, "catalog/time-zones");
        Assert.DoesNotContain("America/Moncton", zones);
        Assert.Contains("America/Regina", zones);
        Assert.Equal(1, c.BusinessCount($"SELECT count(*) FROM organization_catalog_option_policies WHERE tenant_id = '{c.Org}' AND time_zone_catalog_id = '{regina:D}' AND row_version_state_name = 'Superseded';"));
        Assert.Equal(0, c.BusinessCount($"SELECT count(*) FROM organization_catalog_option_policies WHERE tenant_id = '{c.Org}' AND row_version_state_name = 'Staged';"));
    }

    [Fact]
    public async Task ARevertedCommittedChangeBecomesRecoveryBlockedFailsClosedAndTheDualApprovedOperatorReconciliationRestoresService()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-proto-reverted");
        var (commandId, _, digest) = await CommitWithoutSwitchAsync(c, "America/Moncton");
        // The committed change's staged rows are gone (a restore from before the stage, or a hostile delete): nothing reproduces the digest.
        AssertState(await CommitAsync(c, commandId, c.S.Designer), "Committed");

        await C14bCatalogue.WaitAsync(() => c.Head("TIME_ZONE").State == "RecoveryBlocked", RecoveryWait, "recovery to block the unverifiable committed command");
        Assert.Equal("RecoveryBlocked", c.CommandState(commandId));
        Assert.True(c.AuthorityJournalCount("OrganizationCatalogRecoveryBlocked") >= 1, "the independent intake recorded the block");
        C14bCatalogue.AssertRefused(await c.LookupAsync(c.S.Clerk, "catalog/time-zones"), HttpStatusCode.ServiceUnavailable, "CATALOG_INTEGRITY_UNVERIFIED");
        var settings = await c.PutSettingsAsync(c.S.Designer, zone: "America/Winnipeg");
        Assert.False(settings.IsSuccess, "a save validating against a blocked head fails closed: " + settings.Body);

        // Operator reconciliation (m13): operator credential only, a dry run, then two distinct registered approvers.
        var operationId = Guid.CreateVersion7();
        var path = $"/internal/v1/operator/organizations/{c.S.OrganizationId:D}/catalog-heads/reconciliation";
        object Request(bool dryRun, string[]? approvals = null) => new { operation_id = operationId, confirm_organization_id = c.S.OrganizationId, catalog_type_key = "TIME_ZONE", justification = "C14b Stage B reverted committed change", incident_reference = "STAGE-B-C14B", dry_run = dryRun, approvals };
        var asWorkload = await fixture.Authority.SendAsync(HttpMethod.Post, path, TestIdentity.WorkloadToken(), Request(true));
        Assert.True(asWorkload.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, asWorkload.Body);
        var preview = await fixture.Authority.OperatorAsync(HttpMethod.Post, path, Request(true));
        Assert.True(preview.IsSuccess, preview.Body);
        Assert.True(preview.Root.GetProperty("eligible").GetBoolean(), preview.Body);
        Assert.Equal(digest, preview.Root.GetProperty("committed_policy_digest_hex").GetString());
        var shim = JsonDocument.Parse(new JsonObject
        {
            ["approval_statement_sha256"] = preview.Root.GetProperty("approval_statement_sha256").GetString(),
            ["operation_id"] = operationId.ToString("D"),
            ["operation_kind"] = preview.Root.GetProperty("operation_kind").GetString(),
            ["organization_id"] = c.Org,
            ["target"] = new JsonObject { ["authority_user_id"] = Guid.Empty.ToString("D") },
        }.ToJsonString()).RootElement;
        var single = await fixture.Authority.OperatorAsync(HttpMethod.Post, path, Request(false, [TestIdentity.OperatorApproval(shim, "test-synthetic-approver-1")]));
        Assert.False(single.IsSuccess, "one approval is never enough: " + single.Body);
        var reconciled = await fixture.Authority.OperatorAsync(HttpMethod.Post, path, Request(false, [TestIdentity.OperatorApproval(shim, "test-synthetic-approver-1"), TestIdentity.OperatorApproval(shim, "test-synthetic-approver-2")]));
        Assert.True(reconciled.IsSuccess, reconciled.Body);
        Assert.Equal("Committed", c.Head("TIME_ZONE").State);

        // The business rebuilds its rows from the journalled body and finalizes; the reconciled state is served (never the reverted rows).
        await C14bCatalogue.WaitAsync(() => c.Head("TIME_ZONE").State == "Finalized", RecoveryWait, "the business to finalize the reconciled head");
        var zones = await c.LookupKeysAsync(c.S.Clerk, "catalog/time-zones");
        Assert.DoesNotContain("America/Moncton", zones);
    }
}
