using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC13ImportLedgerEvidence : Migration
    {
        /// <summary>
        /// Phase C13, owner decision 2026-11-29 (item 4; WP-0 §3.9, §3.14): durable duplicate-prevention evidence independent of the job's fate.
        /// <c>import_job_rows.source_key_mac_hex</c> and <c>duplicate_mac_key_version</c> hold, from the approval on, the keyed source-key MAC of an
        /// approved item that carries a source record key (never the key or the source key), so its ledger entry can be written from Authority
        /// evidence alone after a crash, a cancellation, an expiry or the source's erasure; the guard keeps them once set.
        /// <c>import_jobs.ledger_reconciled_on</c> is set once when the ledger holds every committed record's entry; it may be set on a terminal
        /// job (the sweeper's later reconciliation). Duplicate-ledger review corrections: <c>approved_keyed_item_count</c> is set with the approval
        /// and frozen by the approval binding (minor 1); the sweeper's failed reconciliation attempts are counted forward-only on a terminal job
        /// (<c>evidence_reconciliation_attempt_count</c>, <c>evidence_reconciliation_attempted_on</c>; M3) and its queue is indexed; another open
        /// import's stored MAC is looked up at commit (M2); a stored MAC may be cleared only for a row whose final outcome is not a commit, once its
        /// job is terminal, erased and reconciled (minor 5, data minimization). Late outcome reconciliation (WP-0 §3.14):
        /// <c>import_jobs.outcome_evidence_read_on</c> is set once, on an approved terminal job, when its outcomes were derived from the Authority's
        /// complete evidence; the update that sets it on a job that has already ended may correct the job's committed, registered-only, not-started
        /// and committed document version counts in the evidence direction only (committed and document versions never fall, not started never
        /// rises, registered-only plus not started never rises, and the three never exceed the job's approved (valid) item count, which the approval binding freezes from the approval on (fifth AI review F4-1) and is frozen
        /// on a terminal job, so Invalid and Excluded rows can never be counted (fourth AI review F4): a business data error that the
        /// evidence shows committed under the import may become committed, third AI review minor 3); otherwise a terminal job's counts stay
        /// frozen. The queue index serves both reconciliations. Third AI review: the sweeper's attempt counters are
        /// <c>evidence_reconciliation_attempt_count</c>/<c>_attempted_on</c> (they count both reconciliations; minor 8) and
        /// <c>evidence_reconciliation_stopped_on</c> is set once, on an approved terminal job, when its reconciliation stopped on an integrity
        /// failure (minor 4; such a job leaves the queue). This migration was edited in place on the unmerged branch: a development or sectest
        /// database migrated with an earlier version must be recreated. The two guard functions are replaced (CREATE OR REPLACE) and restored
        /// on Down.
        /// </summary>
        private const string GuardUpSql = """
            CREATE OR REPLACE FUNCTION public.import_jobs_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.import_job_id IS DISTINCT FROM OLD.import_job_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.requested_by_user_id IS DISTINCT FROM OLD.requested_by_user_id OR NEW.target_form_definition_id IS DISTINCT FROM OLD.target_form_definition_id
                   OR NEW.idempotency_key_digest IS DISTINCT FROM OLD.idempotency_key_digest OR NEW.request_digest_hex IS DISTINCT FROM OLD.request_digest_hex
                   OR NEW.created_on IS DISTINCT FROM OLD.created_on THEN
                    RAISE EXCEPTION 'IMPORT_JOB_IDENTITY_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF (to_jsonb(NEW) - ARRAY['job_lease_owner_text','job_lease_expires_on']) = (to_jsonb(OLD) - ARRAY['job_lease_owner_text','job_lease_expires_on']) THEN
                    RETURN NEW;
                END IF;
                IF NEW.import_job_revision <= OLD.import_job_revision THEN
                    RAISE EXCEPTION 'IMPORT_JOB_REVISION_NOT_INCREASED' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.authority_import_authorization_id IS NOT NULL AND NEW.authority_import_authorization_id IS DISTINCT FROM OLD.authority_import_authorization_id THEN
                    RAISE EXCEPTION 'IMPORT_JOB_AUTHORIZATION_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.authority_import_authorization_id IS NOT NULL AND (
                       NEW.dry_run_digest_hex IS DISTINCT FROM OLD.dry_run_digest_hex OR NEW.parts_digest_hex IS DISTINCT FROM OLD.parts_digest_hex
                       OR NEW.mapping_configuration_json IS DISTINCT FROM OLD.mapping_configuration_json OR NEW.job_seed_digest_hex IS DISTINCT FROM OLD.job_seed_digest_hex
                       OR NEW.owner_subject_kind IS DISTINCT FROM OLD.owner_subject_kind OR NEW.owner_team_id IS DISTINCT FROM OLD.owner_team_id
                       OR NEW.target_form_version_id IS DISTINCT FROM OLD.target_form_version_id OR NEW.import_source_format IS DISTINCT FROM OLD.import_source_format
                       OR NEW.duplicate_resolution_json IS DISTINCT FROM OLD.duplicate_resolution_json OR NEW.duplicate_detection_enabled IS DISTINCT FROM OLD.duplicate_detection_enabled
                       OR NEW.source_keyed_digest_hex IS DISTINCT FROM OLD.source_keyed_digest_hex OR NEW.source_digest_mac_key_version IS DISTINCT FROM OLD.source_digest_mac_key_version
                       OR NEW.validator_rule_set_version IS DISTINCT FROM OLD.validator_rule_set_version OR NEW.job_seed_key_reference IS DISTINCT FROM OLD.job_seed_key_reference
                       OR NEW.job_seed_attempt_id IS DISTINCT FROM OLD.job_seed_attempt_id OR NEW.approved_on IS DISTINCT FROM OLD.approved_on
                       OR NEW.approved_keyed_item_count IS DISTINCT FROM OLD.approved_keyed_item_count
                       OR NEW.valid_item_count IS DISTINCT FROM OLD.valid_item_count
                       OR NEW.sealed_job_seed_bytes IS DISTINCT FROM OLD.sealed_job_seed_bytes AND NEW.sealed_job_seed_bytes IS NOT NULL
                       OR NEW.job_seed_wrapped_key_bytes IS DISTINCT FROM OLD.job_seed_wrapped_key_bytes AND NEW.job_seed_wrapped_key_bytes IS NOT NULL) THEN
                    RAISE EXCEPTION 'IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF NEW.evidence_reconciliation_attempt_count < OLD.evidence_reconciliation_attempt_count
                   OR OLD.evidence_reconciliation_attempted_on IS NOT NULL AND (NEW.evidence_reconciliation_attempted_on IS NULL OR NEW.evidence_reconciliation_attempted_on < OLD.evidence_reconciliation_attempted_on) THEN
                    RAISE EXCEPTION 'IMPORT_JOB_EVIDENCE_ATTEMPTS_FORWARD_ONLY' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.terminal_on IS NOT NULL AND NEW.terminal_on IS DISTINCT FROM OLD.terminal_on
                   OR OLD.artifacts_erased_on IS NOT NULL AND NEW.artifacts_erased_on IS DISTINCT FROM OLD.artifacts_erased_on
                   OR OLD.ledger_reconciled_on IS NOT NULL AND NEW.ledger_reconciled_on IS DISTINCT FROM OLD.ledger_reconciled_on
                   OR OLD.outcome_evidence_read_on IS NOT NULL AND NEW.outcome_evidence_read_on IS DISTINCT FROM OLD.outcome_evidence_read_on
                   OR OLD.evidence_reconciliation_stopped_on IS NOT NULL AND NEW.evidence_reconciliation_stopped_on IS DISTINCT FROM OLD.evidence_reconciliation_stopped_on THEN
                    RAISE EXCEPTION 'IMPORT_JOB_TIMESTAMP_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF NEW.import_job_state = OLD.import_job_state THEN
                    IF OLD.import_job_state IN ('Completed','PartiallyCompleted','Failed','Cancelled','Quarantined','Stale') AND (
                           (to_jsonb(NEW) - ARRAY['import_job_revision','job_modified_on','artifacts_erased_on','ledger_reconciled_on','evidence_reconciliation_attempt_count','evidence_reconciliation_attempted_on','evidence_reconciliation_stopped_on','outcome_evidence_read_on','committed_item_count','registered_only_item_count','not_started_item_count','committed_document_version_count','sealed_job_seed_bytes','job_seed_wrapped_key_bytes','job_lease_owner_text','job_lease_expires_on'])
                           <> (to_jsonb(OLD) - ARRAY['import_job_revision','job_modified_on','artifacts_erased_on','ledger_reconciled_on','evidence_reconciliation_attempt_count','evidence_reconciliation_attempted_on','evidence_reconciliation_stopped_on','outcome_evidence_read_on','committed_item_count','registered_only_item_count','not_started_item_count','committed_document_version_count','sealed_job_seed_bytes','job_seed_wrapped_key_bytes','job_lease_owner_text','job_lease_expires_on'])
                           OR (NEW.committed_item_count, NEW.registered_only_item_count, NEW.not_started_item_count, NEW.committed_document_version_count)
                              IS DISTINCT FROM (OLD.committed_item_count, OLD.registered_only_item_count, OLD.not_started_item_count, OLD.committed_document_version_count)
                              AND NOT (OLD.outcome_evidence_read_on IS NULL AND NEW.outcome_evidence_read_on IS NOT NULL
                                       AND NEW.committed_item_count >= OLD.committed_item_count AND NEW.not_started_item_count <= OLD.not_started_item_count
                                       AND NEW.committed_document_version_count >= OLD.committed_document_version_count
                                       AND NEW.registered_only_item_count + NEW.not_started_item_count <= OLD.registered_only_item_count + OLD.not_started_item_count
                                       AND NEW.committed_item_count + NEW.registered_only_item_count + NEW.not_started_item_count <= NEW.valid_item_count)
                           OR NEW.sealed_job_seed_bytes IS DISTINCT FROM OLD.sealed_job_seed_bytes AND NEW.sealed_job_seed_bytes IS NOT NULL
                           OR NEW.job_seed_wrapped_key_bytes IS DISTINCT FROM OLD.job_seed_wrapped_key_bytes AND NEW.job_seed_wrapped_key_bytes IS NOT NULL) THEN
                        RAISE EXCEPTION 'IMPORT_JOB_TERMINAL' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END IF;
                IF (OLD.import_job_state, NEW.import_job_state) NOT IN (
                    ('Created','Uploaded'), ('Created','Failed'), ('Created','Cancelled'),
                    ('Uploaded','ScanPending'), ('Uploaded','Validated'), ('Uploaded','ReviewRequired'), ('Uploaded','Failed'), ('Uploaded','Cancelled'), ('Uploaded','Quarantined'), ('Uploaded','Stale'),
                    ('ScanPending','Uploaded'), ('ScanPending','Validated'), ('ScanPending','ReviewRequired'), ('ScanPending','Failed'), ('ScanPending','Cancelled'), ('ScanPending','Quarantined'),
                    ('Validated','ReviewRequired'), ('Validated','Approved'), ('Validated','Uploaded'), ('Validated','Failed'), ('Validated','Cancelled'), ('Validated','Quarantined'), ('Validated','Stale'),
                    ('ReviewRequired','Validated'), ('ReviewRequired','Uploaded'), ('ReviewRequired','Failed'), ('ReviewRequired','Cancelled'), ('ReviewRequired','Quarantined'), ('ReviewRequired','Stale'),
                    ('Approved','Processing'), ('Approved','Paused'), ('Approved','Failed'), ('Approved','Cancelled'), ('Approved','Stale'), ('Approved','Quarantined'),
                    ('Processing','Paused'), ('Processing','Completed'), ('Processing','PartiallyCompleted'), ('Processing','Failed'), ('Processing','Cancelled'), ('Processing','Quarantined'), ('Processing','Stale'),
                    ('Paused','Processing'), ('Paused','Failed'), ('Paused','Cancelled'), ('Paused','Quarantined'), ('Paused','Stale'), ('Paused','Completed'), ('Paused','PartiallyCompleted')) THEN
                    RAISE EXCEPTION 'IMPORT_JOB_TRANSITION_REFUSED' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;

            CREATE OR REPLACE FUNCTION public.import_job_rows_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.import_job_row_id IS DISTINCT FROM OLD.import_job_row_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.import_job_id IS DISTINCT FROM OLD.import_job_id
                   OR NEW.item_ordinal IS DISTINCT FROM OLD.item_ordinal OR NEW.row_number IS DISTINCT FROM OLD.row_number
                   OR NEW.item_path IS DISTINCT FROM OLD.item_path OR NEW.parent_item_path IS DISTINCT FROM OLD.parent_item_path
                   OR NEW.item_form_definition_id IS DISTINCT FROM OLD.item_form_definition_id THEN
                    RAISE EXCEPTION 'IMPORT_JOB_ROW_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF (OLD.created_form_record_id IS NOT NULL AND NEW.created_form_record_id IS DISTINCT FROM OLD.created_form_record_id
                    OR OLD.item_candidate_digest_hex IS NOT NULL AND NEW.item_candidate_digest_hex IS DISTINCT FROM OLD.item_candidate_digest_hex)
                   AND EXISTS (SELECT 1 FROM public.import_jobs j WHERE j.import_job_id = OLD.import_job_id AND j.authority_import_authorization_id IS NOT NULL) THEN
                    RAISE EXCEPTION 'IMPORT_JOB_ROW_APPROVED_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.source_key_mac_hex IS NOT NULL AND (NEW.source_key_mac_hex IS DISTINCT FROM OLD.source_key_mac_hex OR NEW.duplicate_mac_key_version IS DISTINCT FROM OLD.duplicate_mac_key_version)
                   AND NOT (NEW.source_key_mac_hex IS NULL AND NEW.duplicate_mac_key_version IS NULL AND NEW.row_outcome_code = OLD.row_outcome_code
                            AND OLD.row_outcome_code IN ('Invalid','Excluded','DataError','NotStarted','RegisteredNotCommitted','ChangedOutsideImport')
                            AND EXISTS (SELECT 1 FROM public.import_jobs j WHERE j.import_job_id = OLD.import_job_id AND j.terminal_on IS NOT NULL
                                        AND j.artifacts_erased_on IS NOT NULL AND j.ledger_reconciled_on IS NOT NULL AND j.outcome_evidence_read_on IS NOT NULL)) THEN
                    RAISE EXCEPTION 'IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.row_outcome_code = 'Committed' AND NEW.row_outcome_code IS DISTINCT FROM 'Committed' THEN
                    RAISE EXCEPTION 'IMPORT_JOB_ROW_COMMITTED_FINAL' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;
            """;

        private const string GuardDownSql = """
            CREATE OR REPLACE FUNCTION public.import_jobs_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.import_job_id IS DISTINCT FROM OLD.import_job_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.requested_by_user_id IS DISTINCT FROM OLD.requested_by_user_id OR NEW.target_form_definition_id IS DISTINCT FROM OLD.target_form_definition_id
                   OR NEW.idempotency_key_digest IS DISTINCT FROM OLD.idempotency_key_digest OR NEW.request_digest_hex IS DISTINCT FROM OLD.request_digest_hex
                   OR NEW.created_on IS DISTINCT FROM OLD.created_on THEN
                    RAISE EXCEPTION 'IMPORT_JOB_IDENTITY_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF (to_jsonb(NEW) - ARRAY['job_lease_owner_text','job_lease_expires_on']) = (to_jsonb(OLD) - ARRAY['job_lease_owner_text','job_lease_expires_on']) THEN
                    RETURN NEW;
                END IF;
                IF NEW.import_job_revision <= OLD.import_job_revision THEN
                    RAISE EXCEPTION 'IMPORT_JOB_REVISION_NOT_INCREASED' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.authority_import_authorization_id IS NOT NULL AND NEW.authority_import_authorization_id IS DISTINCT FROM OLD.authority_import_authorization_id THEN
                    RAISE EXCEPTION 'IMPORT_JOB_AUTHORIZATION_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.authority_import_authorization_id IS NOT NULL AND (
                       NEW.dry_run_digest_hex IS DISTINCT FROM OLD.dry_run_digest_hex OR NEW.parts_digest_hex IS DISTINCT FROM OLD.parts_digest_hex
                       OR NEW.mapping_configuration_json IS DISTINCT FROM OLD.mapping_configuration_json OR NEW.job_seed_digest_hex IS DISTINCT FROM OLD.job_seed_digest_hex
                       OR NEW.owner_subject_kind IS DISTINCT FROM OLD.owner_subject_kind OR NEW.owner_team_id IS DISTINCT FROM OLD.owner_team_id
                       OR NEW.target_form_version_id IS DISTINCT FROM OLD.target_form_version_id OR NEW.import_source_format IS DISTINCT FROM OLD.import_source_format
                       OR NEW.duplicate_resolution_json IS DISTINCT FROM OLD.duplicate_resolution_json OR NEW.duplicate_detection_enabled IS DISTINCT FROM OLD.duplicate_detection_enabled
                       OR NEW.source_keyed_digest_hex IS DISTINCT FROM OLD.source_keyed_digest_hex OR NEW.source_digest_mac_key_version IS DISTINCT FROM OLD.source_digest_mac_key_version
                       OR NEW.validator_rule_set_version IS DISTINCT FROM OLD.validator_rule_set_version OR NEW.job_seed_key_reference IS DISTINCT FROM OLD.job_seed_key_reference
                       OR NEW.job_seed_attempt_id IS DISTINCT FROM OLD.job_seed_attempt_id OR NEW.approved_on IS DISTINCT FROM OLD.approved_on
                       OR NEW.sealed_job_seed_bytes IS DISTINCT FROM OLD.sealed_job_seed_bytes AND NEW.sealed_job_seed_bytes IS NOT NULL
                       OR NEW.job_seed_wrapped_key_bytes IS DISTINCT FROM OLD.job_seed_wrapped_key_bytes AND NEW.job_seed_wrapped_key_bytes IS NOT NULL) THEN
                    RAISE EXCEPTION 'IMPORT_JOB_APPROVAL_BINDING_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.terminal_on IS NOT NULL AND NEW.terminal_on IS DISTINCT FROM OLD.terminal_on
                   OR OLD.artifacts_erased_on IS NOT NULL AND NEW.artifacts_erased_on IS DISTINCT FROM OLD.artifacts_erased_on THEN
                    RAISE EXCEPTION 'IMPORT_JOB_TIMESTAMP_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF NEW.import_job_state = OLD.import_job_state THEN
                    IF OLD.import_job_state IN ('Completed','PartiallyCompleted','Failed','Cancelled','Quarantined','Stale') AND (
                           (to_jsonb(NEW) - ARRAY['import_job_revision','job_modified_on','artifacts_erased_on','sealed_job_seed_bytes','job_seed_wrapped_key_bytes','job_lease_owner_text','job_lease_expires_on'])
                           <> (to_jsonb(OLD) - ARRAY['import_job_revision','job_modified_on','artifacts_erased_on','sealed_job_seed_bytes','job_seed_wrapped_key_bytes','job_lease_owner_text','job_lease_expires_on'])
                           OR NEW.sealed_job_seed_bytes IS DISTINCT FROM OLD.sealed_job_seed_bytes AND NEW.sealed_job_seed_bytes IS NOT NULL
                           OR NEW.job_seed_wrapped_key_bytes IS DISTINCT FROM OLD.job_seed_wrapped_key_bytes AND NEW.job_seed_wrapped_key_bytes IS NOT NULL) THEN
                        RAISE EXCEPTION 'IMPORT_JOB_TERMINAL' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END IF;
                IF (OLD.import_job_state, NEW.import_job_state) NOT IN (
                    ('Created','Uploaded'), ('Created','Failed'), ('Created','Cancelled'),
                    ('Uploaded','ScanPending'), ('Uploaded','Validated'), ('Uploaded','ReviewRequired'), ('Uploaded','Failed'), ('Uploaded','Cancelled'), ('Uploaded','Quarantined'), ('Uploaded','Stale'),
                    ('ScanPending','Uploaded'), ('ScanPending','Validated'), ('ScanPending','ReviewRequired'), ('ScanPending','Failed'), ('ScanPending','Cancelled'), ('ScanPending','Quarantined'),
                    ('Validated','ReviewRequired'), ('Validated','Approved'), ('Validated','Uploaded'), ('Validated','Failed'), ('Validated','Cancelled'), ('Validated','Quarantined'), ('Validated','Stale'),
                    ('ReviewRequired','Validated'), ('ReviewRequired','Uploaded'), ('ReviewRequired','Failed'), ('ReviewRequired','Cancelled'), ('ReviewRequired','Quarantined'), ('ReviewRequired','Stale'),
                    ('Approved','Processing'), ('Approved','Paused'), ('Approved','Failed'), ('Approved','Cancelled'), ('Approved','Stale'), ('Approved','Quarantined'),
                    ('Processing','Paused'), ('Processing','Completed'), ('Processing','PartiallyCompleted'), ('Processing','Failed'), ('Processing','Cancelled'), ('Processing','Quarantined'), ('Processing','Stale'),
                    ('Paused','Processing'), ('Paused','Failed'), ('Paused','Cancelled'), ('Paused','Quarantined'), ('Paused','Stale'), ('Paused','Completed'), ('Paused','PartiallyCompleted')) THEN
                    RAISE EXCEPTION 'IMPORT_JOB_TRANSITION_REFUSED' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;

            CREATE OR REPLACE FUNCTION public.import_job_rows_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.import_job_row_id IS DISTINCT FROM OLD.import_job_row_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.import_job_id IS DISTINCT FROM OLD.import_job_id
                   OR NEW.item_ordinal IS DISTINCT FROM OLD.item_ordinal OR NEW.row_number IS DISTINCT FROM OLD.row_number
                   OR NEW.item_path IS DISTINCT FROM OLD.item_path OR NEW.parent_item_path IS DISTINCT FROM OLD.parent_item_path
                   OR NEW.item_form_definition_id IS DISTINCT FROM OLD.item_form_definition_id THEN
                    RAISE EXCEPTION 'IMPORT_JOB_ROW_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF (OLD.created_form_record_id IS NOT NULL AND NEW.created_form_record_id IS DISTINCT FROM OLD.created_form_record_id
                    OR OLD.item_candidate_digest_hex IS NOT NULL AND NEW.item_candidate_digest_hex IS DISTINCT FROM OLD.item_candidate_digest_hex)
                   AND EXISTS (SELECT 1 FROM public.import_jobs j WHERE j.import_job_id = OLD.import_job_id AND j.authority_import_authorization_id IS NOT NULL) THEN
                    RAISE EXCEPTION 'IMPORT_JOB_ROW_APPROVED_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.row_outcome_code = 'Committed' AND NEW.row_outcome_code IS DISTINCT FROM 'Committed' THEN
                    RAISE EXCEPTION 'IMPORT_JOB_ROW_COMMITTED_FINAL' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ledger_reconciled_on",
                table: "import_jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "duplicate_mac_key_version",
                table: "import_job_rows",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_key_mac_hex",
                table: "import_job_rows",
                type: "character(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "approved_keyed_item_count",
                table: "import_jobs",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "evidence_reconciliation_attempt_count",
                table: "import_jobs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "evidence_reconciliation_attempted_on",
                table: "import_jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "outcome_evidence_read_on",
                table: "import_jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "evidence_reconciliation_stopped_on",
                table: "import_jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_import_jobs_evidence_reconciliation",
                table: "import_jobs",
                columns: new[] { "evidence_reconciliation_attempted_on", "terminal_on", "import_job_id" },
                filter: "terminal_on IS NOT NULL AND authority_import_authorization_id IS NOT NULL AND evidence_reconciliation_stopped_on IS NULL AND (outcome_evidence_read_on IS NULL OR (duplicate_detection_enabled AND ledger_reconciled_on IS NULL))");

            migrationBuilder.CreateIndex(
                name: "ix_import_job_rows_ledger_mac",
                table: "import_job_rows",
                columns: new[] { "source_key_mac_hex", "item_form_definition_id" },
                filter: "source_key_mac_hex IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_import_jobs_evidence_attempts",
                table: "import_jobs",
                sql: "evidence_reconciliation_attempt_count >= 0 AND (evidence_reconciliation_attempted_on IS NULL) = (evidence_reconciliation_attempt_count = 0) AND (evidence_reconciliation_attempted_on IS NULL OR terminal_on IS NOT NULL) AND (approved_keyed_item_count IS NULL OR approved_keyed_item_count >= 0) AND (evidence_reconciliation_stopped_on IS NULL OR (terminal_on IS NOT NULL AND authority_import_authorization_id IS NOT NULL))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_import_jobs_ledger_reconciled",
                table: "import_jobs",
                sql: "ledger_reconciled_on IS NULL OR terminal_on IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_import_jobs_outcome_evidence",
                table: "import_jobs",
                sql: "outcome_evidence_read_on IS NULL OR (terminal_on IS NOT NULL AND authority_import_authorization_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_import_job_rows_ledger_mac",
                table: "import_job_rows",
                sql: "(source_key_mac_hex IS NULL) = (duplicate_mac_key_version IS NULL) AND (source_key_mac_hex IS NULL OR (source_key_mac_hex ~ '^[0-9a-f]{64}$' AND duplicate_mac_key_version >= 1))");

            migrationBuilder.Sql(GuardUpSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(GuardDownSql);

            migrationBuilder.DropIndex(
                name: "ix_import_jobs_evidence_reconciliation",
                table: "import_jobs");

            migrationBuilder.DropIndex(
                name: "ix_import_job_rows_ledger_mac",
                table: "import_job_rows");

            migrationBuilder.DropCheckConstraint(
                name: "ck_import_jobs_evidence_attempts",
                table: "import_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_import_jobs_ledger_reconciled",
                table: "import_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_import_jobs_outcome_evidence",
                table: "import_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_import_job_rows_ledger_mac",
                table: "import_job_rows");

            migrationBuilder.DropColumn(
                name: "approved_keyed_item_count",
                table: "import_jobs");

            migrationBuilder.DropColumn(
                name: "evidence_reconciliation_attempt_count",
                table: "import_jobs");

            migrationBuilder.DropColumn(
                name: "evidence_reconciliation_attempted_on",
                table: "import_jobs");

            migrationBuilder.DropColumn(
                name: "ledger_reconciled_on",
                table: "import_jobs");

            migrationBuilder.DropColumn(
                name: "outcome_evidence_read_on",
                table: "import_jobs");

            migrationBuilder.DropColumn(
                name: "evidence_reconciliation_stopped_on",
                table: "import_jobs");

            migrationBuilder.DropColumn(
                name: "duplicate_mac_key_version",
                table: "import_job_rows");

            migrationBuilder.DropColumn(
                name: "source_key_mac_hex",
                table: "import_job_rows");
        }
    }
}
