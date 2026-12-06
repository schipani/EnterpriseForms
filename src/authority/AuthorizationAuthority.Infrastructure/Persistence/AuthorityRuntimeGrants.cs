using Microsoft.EntityFrameworkCore;

namespace AuthorizationAuthority.Infrastructure.Persistence;

/// <summary>
/// Least-privilege grants for the authority runtime role (authority-postgres-privileges.reference.sql, G08). The runtime
/// role owns nothing, has no DDL, and cannot DELETE from the journal/command tables (append-only to the runtime).
/// Applied by the migration identity after <c>Migrate()</c>; the role itself is created by the cluster bootstrap.
/// </summary>
public static class AuthorityRuntimeGrants
{
    /// <summary>R-53 (C-148): tables the runtime may only read and insert (no UPDATE, no DELETE). E3-M2e (L-8): the data-key ledger. C-188 (D-H7): field-to-form bindings.</summary>
    public static readonly string[] InsertOnlyTables = ["content_item_identities", "content_data_key_bindings", "field_form_bindings",
        // Phase C14b: the journalled body of every catalogue head revision (immutable, replayable).
        "organization_catalog_head_revisions",
        // Phase C16 (OD-AI-9): accepted content dispositions (record purges, disposed field history) are insert-only.
        "record_content_dispositions",
        // Phase C17 (review C17-M7): migration import identity mapping approvals (a changed mapping is a new row).
        "import_identity_mapping_approvals",
        // C16-AIR-R02: the write-once first encryption upgrade of a field.
        "field_protection_first_upgrades",
        // BL-DOCSEC-01 DS-1: the legacy set (written once at activation). (Registrations became mutable in DS-2a.)
        "document_security_legacy_attachments"];

    private static readonly string[] AppendOnlyTables =
    [
        "security_commands", "authority_relationship_edges", "projection_outbox_events",
        "record_manifest_commits", "record_manifest_leaves", "content_integrity_checkpoints", "content_candidate_leaves",
        "search_catalogue_snapshot_entries", "published_form_versions", "protection_census_results", "protection_reconciliation_attestations",
        "platform_journal_entries", "platform_operator_evidence_uses",
    ];

    private static readonly string[] MutableTables =
    [
        "organization_authorization_states", "identity_bindings", "authority_resources", "record_content_heads", "content_change_operations", "integrity_key_registrations",
        "organization_protection_policies", "search_catalogue_snapshots", "authenticated_sessions", "field_search_approvals",
        "organization_role_change_proposals", "organization_membership_requests",
        "platform_operators", "platform_operator_change_proposals", "platform_operator_approvals", "platform_journal_heads",
        "organization_onboarding_requests", "organization_onboarding_owners", "organization_onboarding_approvals",
        "organization_owner_recovery_cases", "organization_owner_recovery_subjects", "organization_owner_recovery_approvals", "organization_recovered_owner_probations",
        "form_version_publications", "share_resource_metadata", "share_document_bindings",
        // Phase C12 WP1: export authorizations (revocation, rebind and the once-only publication binding are updates; never deleted by the runtime).
        "export_authorizations", "export_download_authorizations",
        // Phase C13 WP1: import authorizations and items (revocation, rebind, the single expiry extension and the once-only registration and
        // first-content stamps are updates, guarded by triggers; never deleted by the runtime).
        "import_authorizations", "import_authorization_items",
        // Phase C14b: catalogue heads (revision, registered digest, pending pointer and state are updates) and commands (resolution
        // stamps are updates), guarded by triggers; never deleted by the runtime.
        "organization_catalog_heads", "organization_catalog_commands",
        // BL-LANG-01 (C-245): language pack entitlements (permitted and awaiting sets, revision and actor are updates, guarded by a trigger;
        // never deleted by the runtime).
        "organization_language_entitlements",
        // Phase C15: record access challenges (enable, rotate, disable are updates), unlocks (revocation is an update) and attempt
        // counters (updated in place); never deleted by the runtime.
        "record_access_challenges", "record_access_unlocks", "record_challenge_attempts",
        // Phase C15 outstanding: record security policies (changes are updates) and recovery requests (transitions are updates), guarded
        // by triggers; never deleted by the runtime.
        "record_security_policies", "record_challenge_recovery_requests",
        // Phase C16 (OD-AI-9): retention purge authorizations (approve, reject and withdraw are updates; never deleted by the runtime).
        "retention_purge_authorizations",
        // C17: offboarding cases (stage transitions are updates, guarded by a trigger) and stage approvals (closure is an update); never deleted by the runtime.
        "organization_offboarding_cases", "organization_offboarding_approvals",
        // Phase C17 (OD-AI-15): data-governance grants (decision, execution and revocation are updates); never deleted by the runtime.
        "data_governance_grants",
        // Phase C16: import operator approvals (decision, withdrawal, completion and the lazy expiry are updates, guarded by a trigger;
        // never deleted by the runtime).
        "import_operator_approvals",
        // Phase C16 (C16-AIR-01): legal holds (release is an update guarded by a trigger; never deleted by the runtime).
        "retention_legal_holds",
        // BL-DOCSEC-01 DS-1: the organization document security policy (policy changes and the once-only activation are updates, guarded by a
        // trigger) and attachment intents (binding, consumption and abandonment are updates, guarded by a trigger); never deleted by the runtime.
        "organization_document_security_policies", "document_attachment_intents",
        // BL-DOCSEC-01 DS-2a: registrations (owner PIN commands, verifier re-computation and the purge scrub are updates guarded by a trigger;
        // a protection change must name its authorizing journal entry, checked by a deferred constraint trigger, AI review M-2) and the PIN
        // throttle counters; never deleted by the runtime. Document unlocks are granted separately (<see cref="DocumentUnlockTable"/>).
        "document_security_registrations", "document_pin_attempts",
    ];

    /// <summary>
    /// BL-DOCSEC-01 DS-2a AI review M-2 (G08): document unlocks. The runtime may read and insert them (an insert is checked at commit against the
    /// DocumentUnlockIssued journal entry that names it) and update only the revocation columns (<see cref="DocumentUnlockRuntimeUpdatableColumns"/>);
    /// a revoked unlock is final (trigger). No DELETE or TRUNCATE.
    /// </summary>
    public const string DocumentUnlockTable = "document_access_unlocks";

    /// <summary>The only columns of <see cref="DocumentUnlockTable"/> the runtime may update (column-level grant).</summary>
    public static readonly string[] DocumentUnlockRuntimeUpdatableColumns = ["unlock_revoked_on", "unlock_revocation_reason"];

    /// <summary>
    /// SEC-BL-01 G08 (C-158, A-7 §27 G8-5): the security journal. The runtime may read and insert it and update only the delivery columns
    /// (<see cref="JournalImmutabilitySql.RuntimeUpdatableColumns"/>); immutable fields and delivery-state transitions are enforced by triggers.
    /// </summary>
    public const string JournalTable = "security_journal_entries";

    /// <summary>SEC-BL-01 G08 (A-7 §27 G8-6, OI-DR-2): the NOLOGIN read-only role of the journal verifier. Created here; holds no credential.</summary>
    public const string JournalVerifierRole = "authority_journal_verifier";

    /// <summary>G08: the organization head columns the journal verifier reads (column-level SELECT; nothing else of the organization state).</summary>
    public static readonly string[] JournalVerifierOrganizationColumns =
    [
        "organization_id", "authorization_revision", "latest_security_journal_digest", "content_integrity_revision", "latest_content_journal_digest", "audit_journal_revision", "latest_audit_journal_digest",
    ];

    /// <summary>IX-1: the NOLOGIN read-only role of the future indexed-search query path (IX-3). Created here; holds no credential.</summary>
    public const string SearchReaderRole = "authority_search_reader";

    /// <summary>
    /// IX-1/IX-2: columns of search_record_entries the runtime may update — the S-B and (IX-2) S-C scope timestamps and their
    /// observability attempts only; everything else is delete-and-insert.
    /// </summary>
    public static readonly string[] SearchEntryUpdatableColumns = ["last_seal_verified_on", "last_seal_attempted_on", "last_seal_attempt_outcome_code", "last_deep_verified_on", "last_deep_attempted_on", "last_deep_attempt_outcome_code"];

    /// <summary>Tables of schema authority that the search reader may read (design §5.1).</summary>
    public static readonly string[] SearchReaderAuthorityTables =
    [
        "record_content_heads", "authority_resources", "record_manifest_commits", "record_manifest_leaves", "organization_authorization_states", "field_search_approvals", "authority_relationship_edges",
    ];

    /// <summary>Every table the runtime role may touch; a model table missing here is a startup defect caught by the unit test, not in Docker.</summary>
    public static IReadOnlyCollection<string> GrantedTables => [JournalTable, DocumentUnlockTable, .. AppendOnlyTables, .. InsertOnlyTables, .. MutableTables, .. Configurations.SearchIndexSchema.DerivedTables, .. Configurations.SearchIndexSchema.StateTables, .. Configurations.SearchIndexSchema.ResultTables, .. Configurations.SearchAccessSchema.AllTables];

    /// <param name="searchReaderLogin">IX-3: the LOGIN user of the indexed-search query path (created by the cluster bootstrap with its
    /// own credential, never by a migration); it is made a member of <see cref="SearchReaderRole"/> and gets the reader's role settings.
    /// Null or empty: no reader login (the query path is then unconfigured and fails closed).</param>
    /// <param name="journalVerifierLogin">SEC-BL-01 G08 (OI-DR-2): the LOGIN user of the journal verifier (created by the cluster bootstrap with its
    /// own credential); it is made a member of <see cref="JournalVerifierRole"/>. Null or empty: none (the verifier then uses the runtime credential
    /// in a server-enforced read-only transaction, as before).</param>
    public static void Apply(DbContext context, string runtimeRole, string? searchReaderLogin = null, string? journalVerifierLogin = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!System.Text.RegularExpressions.Regex.IsMatch(runtimeRole, "^[a-z_][a-z0-9_]{0,62}$"))
        {
            throw new ArgumentException("runtime role must be a plain lowercase identifier", nameof(runtimeRole));
        }

        if (!string.IsNullOrEmpty(searchReaderLogin) && (!System.Text.RegularExpressions.Regex.IsMatch(searchReaderLogin, "^[a-z_][a-z0-9_]{0,62}$") || searchReaderLogin == runtimeRole || searchReaderLogin == SearchReaderRole))
        {
            throw new ArgumentException("the search reader login must be a plain lowercase identifier distinct from the runtime role and the reader role", nameof(searchReaderLogin));
        }

        if (!string.IsNullOrEmpty(journalVerifierLogin) && (!System.Text.RegularExpressions.Regex.IsMatch(journalVerifierLogin, "^[a-z_][a-z0-9_]{0,62}$") || journalVerifierLogin == runtimeRole
            || journalVerifierLogin == JournalVerifierRole || journalVerifierLogin == searchReaderLogin || journalVerifierLogin == SearchReaderRole))
        {
            throw new ArgumentException("the journal verifier login must be a plain lowercase identifier distinct from the runtime, reader and verifier roles", nameof(journalVerifierLogin));
        }

        var schema = AuthorityDbContext.SchemaName;
        var statements = new List<string>
        {
            $"REVOKE ALL ON SCHEMA {schema} FROM PUBLIC",
            $"GRANT USAGE ON SCHEMA {schema} TO {runtimeRole}",
            $"REVOKE ALL ON ALL TABLES IN SCHEMA {schema} FROM {runtimeRole}",
        };
        foreach (var table in AppendOnlyTables)
        {
            statements.Add($"GRANT SELECT, INSERT, UPDATE ON {schema}.{table} TO {runtimeRole}");
        }

        foreach (var table in MutableTables)
        {
            statements.Add($"GRANT SELECT, INSERT, UPDATE ON {schema}.{table} TO {runtimeRole}");
        }

        // G08 (A-7 §27 G8-5): read and append the journal; update only the delivery columns. No DELETE or TRUNCATE.
        statements.Add($"GRANT SELECT, INSERT ON {schema}.{JournalTable} TO {runtimeRole}");
        statements.Add($"GRANT UPDATE ({string.Join(", ", JournalImmutabilitySql.RuntimeUpdatableColumns)}) ON {schema}.{JournalTable} TO {runtimeRole}");
        // DS-2a AI review M-2: read and insert unlocks; update only the revocation columns.
        statements.Add($"GRANT SELECT, INSERT ON {schema}.{DocumentUnlockTable} TO {runtimeRole}");
        statements.Add($"GRANT UPDATE ({string.Join(", ", DocumentUnlockRuntimeUpdatableColumns)}) ON {schema}.{DocumentUnlockTable} TO {runtimeRole}");
        statements.Add($"GRANT SELECT ON {schema}.ef_migrations_history TO {runtimeRole}");
        foreach (var table in InsertOnlyTables)
        {
            statements.Add($"GRANT SELECT, INSERT ON {schema}.{table} TO {runtimeRole}"); // R-53: never updated or deleted
        }
        statements.AddRange(SearchIndexStatements(runtimeRole));
        statements.AddRange(SearchAccessStatements(runtimeRole));
        if (!string.IsNullOrEmpty(searchReaderLogin))
        {
            statements.AddRange(SearchReaderLoginStatements(searchReaderLogin));
        }

        statements.AddRange(JournalVerifierStatements(journalVerifierLogin));
        foreach (var statement in statements)
        {
#pragma warning disable EF1002 // identifiers are validated by regex above and come from configuration, never from request input
            context.Database.ExecuteSqlRaw(statement);
#pragma warning restore EF1002
        }
    }

    /// <summary>
    /// SEC-BL-01 G08 (A-7 §27 G8-6, OI-DR-2): the journal verifier's read-only role: schema usage, SELECT on the journal and the platform journal,
    /// and column-level SELECT on the organization head columns. No INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES or TRIGGER anywhere; not a member
    /// of the runtime role. The login (if configured) only inherits this role and defaults to read-only transactions.
    /// </summary>
    public static IEnumerable<string> JournalVerifierStatements(string? journalVerifierLogin)
    {
        var schema = AuthorityDbContext.SchemaName;
        yield return $"DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{JournalVerifierRole}') THEN CREATE ROLE {JournalVerifierRole} NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS; END IF; END $$";
        yield return $"REVOKE ALL ON ALL TABLES IN SCHEMA {schema} FROM {JournalVerifierRole}";
        yield return $"GRANT USAGE ON SCHEMA {schema} TO {JournalVerifierRole}";
        yield return $"GRANT SELECT ON {schema}.{JournalTable} TO {JournalVerifierRole}";
        yield return $"GRANT SELECT ON {schema}.platform_journal_entries TO {JournalVerifierRole}";
        yield return $"GRANT SELECT ({string.Join(", ", JournalVerifierOrganizationColumns)}) ON {schema}.organization_authorization_states TO {JournalVerifierRole}";
        if (!string.IsNullOrEmpty(journalVerifierLogin))
        {
            yield return $"GRANT {JournalVerifierRole} TO {journalVerifierLogin}";
            yield return $"ALTER ROLE {journalVerifierLogin} SET default_transaction_read_only = on";
        }
    }

    /// <summary>
    /// IX-5a (C-147): grants on schema authority_search_access. The runtime (the maintainer) inserts and deletes derived rows and
    /// inserts and compare-and-set updates checkpoints; nothing is updated in place otherwise, and it holds no DDL. The search
    /// reader gets nothing in this schema: no search path can read Tier 2 rows in IX-5a.
    /// </summary>
    public static IEnumerable<string> SearchAccessStatements(string runtimeRole)
    {
        var access = Configurations.SearchAccessSchema.Name;
        yield return $"REVOKE ALL ON SCHEMA {access} FROM PUBLIC";
        yield return $"GRANT USAGE ON SCHEMA {access} TO {runtimeRole}";
        yield return $"REVOKE ALL ON ALL TABLES IN SCHEMA {access} FROM {runtimeRole}";
        foreach (var table in Configurations.SearchAccessSchema.DerivedTables)
        {
            yield return $"GRANT SELECT, INSERT, DELETE ON {access}.{table} TO {runtimeRole}";
        }

        foreach (var table in Configurations.SearchAccessSchema.StateTables)
        {
            yield return $"GRANT SELECT, INSERT, UPDATE ON {access}.{table} TO {runtimeRole}";
        }

        // IX-5 M1/M2: the verification state is replaced in place by the sweep and deleted by rebuild and quarantine.
        foreach (var table in Configurations.SearchAccessSchema.VerificationTables)
        {
            yield return $"GRANT SELECT, INSERT, UPDATE, DELETE ON {access}.{table} TO {runtimeRole}";
        }

        // IX-5c sampling evidence: appended and purged by retention; never updated.
        foreach (var table in Configurations.SearchAccessSchema.EvidenceTables)
        {
            yield return $"GRANT SELECT, INSERT, DELETE ON {access}.{table} TO {runtimeRole}";
        }

        yield return $"REVOKE ALL ON FUNCTION {access}.current_organization_id() FROM PUBLIC";
        yield return $"GRANT EXECUTE ON FUNCTION {access}.current_organization_id() TO {runtimeRole}";
        yield return $"DO $$ BEGIN IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{SearchReaderRole}') THEN EXECUTE 'REVOKE ALL ON SCHEMA {access} FROM {SearchReaderRole}'; EXECUTE 'REVOKE ALL ON ALL TABLES IN SCHEMA {access} FROM {SearchReaderRole}'; END IF; END $$";
    }

    /// <summary>
    /// IX-1 (design §5.1, R1 §B.6): grants on schema authority_search. The runtime may insert and delete derived rows but never
    /// update them (except the S-B timestamps), may maintain state rows, and holds no DDL. The search reader is SELECT-only and
    /// read-only by default. Neither role's statements, bind parameters or error details reach the server log (§5.3, §17.4).
    /// </summary>
    public static IEnumerable<string> SearchIndexStatements(string runtimeRole)
    {
        var search = Configurations.SearchIndexSchema.Name;
        var reader = SearchReaderRole;
        yield return $"REVOKE ALL ON SCHEMA {search} FROM PUBLIC";
        yield return $"GRANT USAGE ON SCHEMA {search} TO {runtimeRole}";
        yield return $"REVOKE ALL ON ALL TABLES IN SCHEMA {search} FROM {runtimeRole}";
        foreach (var table in Configurations.SearchIndexSchema.DerivedTables)
        {
            yield return $"GRANT SELECT, INSERT, DELETE ON {search}.{table} TO {runtimeRole}";
        }

        yield return $"GRANT UPDATE ({string.Join(", ", SearchEntryUpdatableColumns)}) ON {search}.search_record_entries TO {runtimeRole}";
        foreach (var table in Configurations.SearchIndexSchema.StateTables)
        {
            yield return $"GRANT SELECT, INSERT, UPDATE ON {search}.{table} TO {runtimeRole}";
        }

        // IX-3 (§18.4): result snapshots are inserted and deleted (expiry, invalidation, eviction). The only update is the page's
        // served-on timestamp (D-IX3-2), which also gives the row-lock privilege the purge's FOR UPDATE SKIP LOCKED needs.
        foreach (var table in Configurations.SearchIndexSchema.ResultTables)
        {
            yield return $"GRANT SELECT, INSERT, DELETE ON {search}.{table} TO {runtimeRole}";
        }

        yield return $"GRANT UPDATE (last_page_served_on) ON {search}.search_result_snapshots TO {runtimeRole}";

        yield return $"REVOKE ALL ON FUNCTION {search}.current_organization_id() FROM PUBLIC";
        yield return $"GRANT EXECUTE ON FUNCTION {search}.current_organization_id() TO {runtimeRole}";
        yield return $"REVOKE ALL ON FUNCTION {search}.enforce_content_revision_synchronization() FROM PUBLIC";

        yield return $"DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{reader}') THEN CREATE ROLE {reader} NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS; END IF; END $$";
        yield return $"GRANT USAGE ON SCHEMA {search} TO {reader}";
        yield return $"GRANT USAGE ON SCHEMA {AuthorityDbContext.SchemaName} TO {reader}";
        yield return $"REVOKE ALL ON ALL TABLES IN SCHEMA {search} FROM {reader}";
        yield return $"GRANT SELECT ON ALL TABLES IN SCHEMA {search} TO {reader}";
        foreach (var table in SearchReaderAuthorityTables)
        {
            yield return $"GRANT SELECT ON {AuthorityDbContext.SchemaName}.{table} TO {reader}";
        }

        yield return $"GRANT EXECUTE ON FUNCTION {search}.current_organization_id() TO {reader}";
        yield return $"ALTER ROLE {reader} SET default_transaction_read_only = on";
        foreach (var role in new[] { runtimeRole, reader })
        {
            yield return $"ALTER ROLE {role} SET log_parameter_max_length = 0";
            yield return $"ALTER ROLE {role} SET log_parameter_max_length_on_error = 0";
            yield return $"ALTER ROLE {role} SET log_error_verbosity = 'terse'";
            yield return $"ALTER ROLE {role} SET log_statement = 'none'";
        }
    }

    /// <summary>
    /// IX-3 (design §5.1, D-IX1-4): the reader's LOGIN user. Role settings are per login role, so the read-only default and the
    /// logging settings are applied to the login user too. It must not hold any other role (checked by the privilege test).
    /// </summary>
    public static IEnumerable<string> SearchReaderLoginStatements(string searchReaderLogin)
    {
        yield return $"GRANT {SearchReaderRole} TO {searchReaderLogin}";
        yield return $"ALTER ROLE {searchReaderLogin} SET default_transaction_read_only = on";
        yield return $"ALTER ROLE {searchReaderLogin} SET log_parameter_max_length = 0";
        yield return $"ALTER ROLE {searchReaderLogin} SET log_parameter_max_length_on_error = 0";
        yield return $"ALTER ROLE {searchReaderLogin} SET log_error_verbosity = 'terse'";
        yield return $"ALTER ROLE {searchReaderLogin} SET log_statement = 'none'";
    }
}
