using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC13ImportJobs : Migration
    {
        /// <summary>
        /// Phase C13 WP2/WP3 (WP-0 §3.12, §5): schema-owned guards. <c>import_jobs</c>: identity columns are immutable; an update that
        /// changes only the two lease columns passes unchanged in any state (the lease statements never touch the revision); every other
        /// update strictly increases the revision; the Authority authorization id is set once and never changed or cleared; once it is set
        /// the bound inputs (dry-run, parts and seed digests, mapping, owner subject, form version, format, duplicate choices) are frozen and
        /// the sealed seed and its wrapped key may only stay equal or become NULL (crypto-erase); <c>terminal_on</c> and
        /// <c>artifacts_erased_on</c> are set once; the state machine is forward-only (the same table as <c>ImportJobStates.Transitions</c>;
        /// a same-state update only while not terminal, except that a terminal job may still be crypto-erased by the sweeper).
        /// <c>import_job_parts</c>: identity is immutable; a committed part changes only by purge (wrapped key erased, purge time set once);
        /// a purged part never changes. <c>import_job_rows</c>: structural identity is immutable; the derived record id and the item candidate
        /// digest are set once after the job's approval; a <c>Committed</c> outcome is final. <c>import_duplicate_keys</c> and
        /// <c>import_duplicate_mac_keys</c> are insert-only. The runtime role cannot alter or drop these functions (G08); a database
        /// administrator still can, and is detected by the Authority-held digests and evidence.
        /// </summary>
        private const string GuardSql = """
            CREATE FUNCTION public.import_jobs_guard() RETURNS trigger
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

            CREATE TRIGGER trg_import_jobs_guard BEFORE UPDATE ON import_jobs FOR EACH ROW EXECUTE FUNCTION public.import_jobs_guard();

            CREATE FUNCTION public.import_job_parts_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.import_job_part_id IS DISTINCT FROM OLD.import_job_part_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.import_job_id IS DISTINCT FROM OLD.import_job_id
                   OR NEW.part_content_kind_name IS DISTINCT FROM OLD.part_content_kind_name OR NEW.report_kind_name IS DISTINCT FROM OLD.report_kind_name
                   OR NEW.part_sequence_number IS DISTINCT FROM OLD.part_sequence_number OR NEW.part_attempt_id IS DISTINCT FROM OLD.part_attempt_id
                   OR NEW.storage_object_key IS DISTINCT FROM OLD.storage_object_key OR NEW.part_created_on IS DISTINCT FROM OLD.part_created_on THEN
                    RAISE EXCEPTION 'IMPORT_JOB_PART_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.part_purged_on IS NOT NULL AND to_jsonb(NEW) IS DISTINCT FROM to_jsonb(OLD) THEN
                    RAISE EXCEPTION 'IMPORT_JOB_PART_PURGED' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.part_committed_on IS NOT NULL AND (
                       NEW.part_committed_on IS DISTINCT FROM OLD.part_committed_on OR NEW.encryption_key_reference IS DISTINCT FROM OLD.encryption_key_reference
                       OR NEW.ciphertext_byte_length IS DISTINCT FROM OLD.ciphertext_byte_length OR NEW.plaintext_byte_length IS DISTINCT FROM OLD.plaintext_byte_length
                       OR NEW.ciphertext_sha256_hex IS DISTINCT FROM OLD.ciphertext_sha256_hex
                       OR NEW.wrapped_data_key_bytes IS DISTINCT FROM OLD.wrapped_data_key_bytes AND NEW.wrapped_data_key_bytes IS NOT NULL) THEN
                    RAISE EXCEPTION 'IMPORT_JOB_PART_COMMITTED_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;

            CREATE TRIGGER trg_import_job_parts_guard BEFORE UPDATE ON import_job_parts FOR EACH ROW EXECUTE FUNCTION public.import_job_parts_guard();

            CREATE FUNCTION public.import_job_rows_guard() RETURNS trigger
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

            CREATE TRIGGER trg_import_job_rows_guard BEFORE UPDATE ON import_job_rows FOR EACH ROW EXECUTE FUNCTION public.import_job_rows_guard();

            CREATE FUNCTION public.import_ledger_insert_only_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                RAISE EXCEPTION 'IMPORT_LEDGER_INSERT_ONLY' USING ERRCODE = 'check_violation';
            END
            $guard$;

            CREATE TRIGGER trg_import_duplicate_keys_guard BEFORE UPDATE ON import_duplicate_keys FOR EACH ROW EXECUTE FUNCTION public.import_ledger_insert_only_guard();
            CREATE TRIGGER trg_import_duplicate_mac_keys_guard BEFORE UPDATE ON import_duplicate_mac_keys FOR EACH ROW EXECUTE FUNCTION public.import_ledger_insert_only_guard();

            REVOKE ALL ON FUNCTION public.import_jobs_guard() FROM PUBLIC;
            REVOKE ALL ON FUNCTION public.import_job_parts_guard() FROM PUBLIC;
            REVOKE ALL ON FUNCTION public.import_job_rows_guard() FROM PUBLIC;
            REVOKE ALL ON FUNCTION public.import_ledger_insert_only_guard() FROM PUBLIC;
            """;

        private const string DropGuardSql = "DROP TRIGGER IF EXISTS trg_import_duplicate_mac_keys_guard ON import_duplicate_mac_keys; DROP TRIGGER IF EXISTS trg_import_duplicate_keys_guard ON import_duplicate_keys; DROP TRIGGER IF EXISTS trg_import_job_rows_guard ON import_job_rows; DROP TRIGGER IF EXISTS trg_import_job_parts_guard ON import_job_parts; DROP TRIGGER IF EXISTS trg_import_jobs_guard ON import_jobs; DROP FUNCTION IF EXISTS public.import_ledger_insert_only_guard(); DROP FUNCTION IF EXISTS public.import_job_rows_guard(); DROP FUNCTION IF EXISTS public.import_job_parts_guard(); DROP FUNCTION IF EXISTS public.import_jobs_guard();";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_user_notifications_kind",
                table: "user_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_notifications_single_target",
                table: "user_notifications");

            migrationBuilder.AddColumn<Guid>(
                name: "target_import_job_id",
                table: "user_notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "import_duplicate_mac_keys",
                columns: table => new
                {
                    import_duplicate_mac_key_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    duplicate_mac_key_version = table.Column<int>(type: "integer", nullable: false),
                    wrapped_mac_key_bytes = table.Column<byte[]>(type: "bytea", nullable: false),
                    mac_key_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    mac_key_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_duplicate_mac_keys", x => x.import_duplicate_mac_key_id);
                    table.CheckConstraint("ck_import_duplicate_mac_keys_version", "duplicate_mac_key_version >= 1 AND octet_length(wrapped_mac_key_bytes) > 0");
                    table.ForeignKey(
                        name: "fk_import_duplicate_mac_keys_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "import_jobs",
                columns: table => new
                {
                    import_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_form_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_form_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    import_source_format = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    import_job_state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    import_job_revision = table.Column<long>(type: "bigint", nullable: false),
                    idempotency_key_digest = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    request_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    source_keyed_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    source_digest_mac_key_version = table.Column<int>(type: "integer", nullable: true),
                    source_byte_length = table.Column<long>(type: "bigint", nullable: false),
                    received_part_count = table.Column<int>(type: "integer", nullable: false),
                    parts_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    mapping_configuration_json = table.Column<string>(type: "jsonb", nullable: true),
                    dry_run_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    validator_rule_set_version = table.Column<int>(type: "integer", nullable: false),
                    sealed_job_seed_bytes = table.Column<byte[]>(type: "bytea", nullable: true),
                    job_seed_wrapped_key_bytes = table.Column<byte[]>(type: "bytea", nullable: true),
                    job_seed_key_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    job_seed_attempt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    job_seed_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    authority_import_authorization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    owner_subject_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    owner_team_id = table.Column<Guid>(type: "uuid", nullable: true),
                    duplicate_detection_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    duplicate_resolution_json = table.Column<string>(type: "jsonb", nullable: true),
                    job_lease_owner_text = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    job_lease_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    registration_attempt_number = table.Column<int>(type: "integer", nullable: false),
                    pacing_reserved_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    item_count = table.Column<int>(type: "integer", nullable: false),
                    valid_item_count = table.Column<int>(type: "integer", nullable: false),
                    error_item_count = table.Column<int>(type: "integer", nullable: false),
                    excluded_item_count = table.Column<int>(type: "integer", nullable: false),
                    document_entry_count = table.Column<int>(type: "integer", nullable: false),
                    committed_item_count = table.Column<int>(type: "integer", nullable: false),
                    registered_only_item_count = table.Column<int>(type: "integer", nullable: false),
                    not_started_item_count = table.Column<int>(type: "integer", nullable: false),
                    rejected_document_count = table.Column<int>(type: "integer", nullable: false),
                    committed_document_version_count = table.Column<int>(type: "integer", nullable: false),
                    last_error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    state_reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    consecutive_failure_count = table.Column<int>(type: "integer", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    dry_run_completed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    terminal_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    artifacts_erased_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    job_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_jobs", x => x.import_job_id);
                    table.CheckConstraint("ck_import_jobs_approval", "(authority_import_authorization_id IS NULL OR (dry_run_digest_hex IS NOT NULL AND parts_digest_hex IS NOT NULL AND mapping_configuration_json IS NOT NULL AND job_seed_digest_hex IS NOT NULL AND target_form_version_id IS NOT NULL AND approved_on IS NOT NULL)) AND (import_job_state NOT IN ('Approved','Processing','Paused','Completed','PartiallyCompleted') OR authority_import_authorization_id IS NOT NULL)");
                    table.CheckConstraint("ck_import_jobs_codes", "(last_error_code IS NULL OR last_error_code ~ '^[A-Z0-9_]{1,64}$') AND (state_reason_code IS NULL OR state_reason_code ~ '^[A-Z0-9_]{1,64}$')");
                    table.CheckConstraint("ck_import_jobs_counts", "import_job_revision >= 1 AND source_byte_length >= 0 AND received_part_count >= 0 AND validator_rule_set_version >= 0 AND registration_attempt_number >= 0 AND item_count >= 0 AND valid_item_count >= 0 AND error_item_count >= 0 AND excluded_item_count >= 0 AND document_entry_count >= 0 AND committed_item_count >= 0 AND registered_only_item_count >= 0 AND not_started_item_count >= 0 AND rejected_document_count >= 0 AND committed_document_version_count >= 0 AND consecutive_failure_count >= 0");
                    table.CheckConstraint("ck_import_jobs_digests", "idempotency_key_digest ~ '^[0-9a-f]{64}$' AND request_digest_hex ~ '^[0-9a-f]{64}$' AND (source_keyed_digest_hex IS NULL OR source_keyed_digest_hex ~ '^[0-9a-f]{64}$') AND (parts_digest_hex IS NULL OR parts_digest_hex ~ '^[0-9a-f]{64}$') AND (dry_run_digest_hex IS NULL OR dry_run_digest_hex ~ '^[0-9a-f]{64}$') AND (job_seed_digest_hex IS NULL OR job_seed_digest_hex ~ '^[0-9a-f]{64}$')");
                    table.CheckConstraint("ck_import_jobs_erased", "artifacts_erased_on IS NULL OR (terminal_on IS NOT NULL AND sealed_job_seed_bytes IS NULL)");
                    table.CheckConstraint("ck_import_jobs_format", "import_source_format IS NULL OR import_source_format IN ('Csv','Json','JsonArchive')");
                    table.CheckConstraint("ck_import_jobs_owner", "(owner_subject_kind = 'User' AND owner_team_id IS NULL) OR (owner_subject_kind = 'Team' AND owner_team_id IS NOT NULL)");
                    table.CheckConstraint("ck_import_jobs_seed", "(sealed_job_seed_bytes IS NULL) = (job_seed_wrapped_key_bytes IS NULL) AND (sealed_job_seed_bytes IS NULL OR job_seed_key_reference IS NOT NULL)");
                    table.CheckConstraint("ck_import_jobs_source_digest", "(source_keyed_digest_hex IS NULL) = (source_digest_mac_key_version IS NULL) AND (source_digest_mac_key_version IS NULL OR source_digest_mac_key_version >= 1)");
                    table.CheckConstraint("ck_import_jobs_state", "import_job_state IN ('Created','Uploaded','ScanPending','Validated','ReviewRequired','Approved','Processing','Paused','Completed','PartiallyCompleted','Failed','Cancelled','Quarantined','Stale')");
                    table.CheckConstraint("ck_import_jobs_terminal", "(import_job_state IN ('Completed','PartiallyCompleted','Failed','Cancelled','Quarantined','Stale')) = (terminal_on IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_import_jobs_form",
                        column: x => x.target_form_definition_id,
                        principalTable: "form_definitions",
                        principalColumn: "form_definition_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_import_jobs_form_version",
                        column: x => x.target_form_version_id,
                        principalTable: "form_versions",
                        principalColumn: "form_version_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_import_jobs_requester",
                        column: x => x.requested_by_user_id,
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_import_jobs_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "import_duplicate_keys",
                columns: table => new
                {
                    import_duplicate_key_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_form_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    duplicate_key_kind_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    duplicate_mac_key_version = table.Column<int>(type: "integer", nullable: false),
                    source_key_mac_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    import_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: true),
                    duplicate_key_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_duplicate_keys", x => x.import_duplicate_key_id);
                    table.CheckConstraint("ck_import_duplicate_keys_kind", "duplicate_key_kind_name IN ('RecordKey','SourceDigest')");
                    table.CheckConstraint("ck_import_duplicate_keys_mac", "duplicate_mac_key_version >= 1 AND source_key_mac_hex ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_import_duplicate_keys_record", "(duplicate_key_kind_name = 'RecordKey') = (form_record_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_import_duplicate_keys_form",
                        column: x => x.target_form_definition_id,
                        principalTable: "form_definitions",
                        principalColumn: "form_definition_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_import_duplicate_keys_job",
                        column: x => x.import_job_id,
                        principalTable: "import_jobs",
                        principalColumn: "import_job_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_import_duplicate_keys_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "import_job_parts",
                columns: table => new
                {
                    import_job_part_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    import_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    part_content_kind_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    report_kind_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    part_sequence_number = table.Column<int>(type: "integer", nullable: false),
                    part_attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_object_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    wrapped_data_key_bytes = table.Column<byte[]>(type: "bytea", nullable: true),
                    encryption_key_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ciphertext_byte_length = table.Column<long>(type: "bigint", nullable: false),
                    plaintext_byte_length = table.Column<long>(type: "bigint", nullable: false),
                    ciphertext_sha256_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    part_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    part_committed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    part_purged_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_job_parts", x => x.import_job_part_id);
                    table.CheckConstraint("ck_import_job_parts_committed", "part_committed_on IS NULL OR (ciphertext_sha256_hex IS NOT NULL AND encryption_key_reference IS NOT NULL AND (wrapped_data_key_bytes IS NOT NULL OR part_purged_on IS NOT NULL))");
                    table.CheckConstraint("ck_import_job_parts_digests", "ciphertext_sha256_hex IS NULL OR ciphertext_sha256_hex ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_import_job_parts_kind", "part_content_kind_name IN ('SourcePart','Report')");
                    table.CheckConstraint("ck_import_job_parts_purged", "part_purged_on IS NULL OR wrapped_data_key_bytes IS NULL");
                    table.CheckConstraint("ck_import_job_parts_report_kind", "(part_content_kind_name = 'Report') = (report_kind_name IS NOT NULL) AND (report_kind_name IS NULL OR report_kind_name IN ('DryRun','Execution'))");
                    table.CheckConstraint("ck_import_job_parts_sequence", "part_sequence_number >= 1 AND ciphertext_byte_length >= 0 AND plaintext_byte_length >= 0");
                    table.ForeignKey(
                        name: "fk_import_job_parts_job",
                        column: x => x.import_job_id,
                        principalTable: "import_jobs",
                        principalColumn: "import_job_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_import_job_parts_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "import_job_rows",
                columns: table => new
                {
                    import_job_row_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    import_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_ordinal = table.Column<int>(type: "integer", nullable: false),
                    row_number = table.Column<int>(type: "integer", nullable: false),
                    item_path = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    parent_item_path = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    item_form_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    row_outcome_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    row_issue_codes_json = table.Column<string>(type: "jsonb", nullable: true),
                    created_form_record_id = table.Column<Guid>(type: "uuid", nullable: true),
                    item_candidate_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    document_entry_count = table.Column<int>(type: "integer", nullable: false),
                    committed_document_version_count = table.Column<int>(type: "integer", nullable: false),
                    row_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_job_rows", x => x.import_job_row_id);
                    table.CheckConstraint("ck_import_job_rows_committed", "row_outcome_code <> 'Committed' OR created_form_record_id IS NOT NULL");
                    table.CheckConstraint("ck_import_job_rows_digest", "item_candidate_digest_hex IS NULL OR item_candidate_digest_hex ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_import_job_rows_numbers", "item_ordinal >= 0 AND row_number >= 1 AND document_entry_count >= 0 AND committed_document_version_count >= 0");
                    table.CheckConstraint("ck_import_job_rows_outcome", "row_outcome_code IN ('Valid','Invalid','Excluded','Committed','RegisteredNotCommitted','NotStarted','DataError','ChangedOutsideImport')");
                    table.CheckConstraint("ck_import_job_rows_parent", "parent_item_path IS DISTINCT FROM item_path");
                    table.ForeignKey(
                        name: "fk_import_job_rows_form",
                        column: x => x.item_form_definition_id,
                        principalTable: "form_definitions",
                        principalColumn: "form_definition_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_import_job_rows_job",
                        column: x => x.import_job_id,
                        principalTable: "import_jobs",
                        principalColumn: "import_job_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_import_job_rows_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "uq_user_notifications_import",
                table: "user_notifications",
                columns: new[] { "tenant_id", "recipient_user_id", "notification_kind_name", "target_import_job_id" },
                unique: true,
                filter: "target_import_job_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notifications_import_target",
                table: "user_notifications",
                sql: "(notification_kind_name IN ('ImportReviewRequired','ImportCompleted','ImportFailed')) = (target_import_job_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notifications_kind",
                table: "user_notifications",
                sql: "notification_kind_name IN ('ShareGranted','ShareScopeChanged','ShareRevoked','OwnershipReceived','UploadReady','UploadRejected','UploadFailed','ExportReady','ExportInvalidated','ImportReviewRequired','ImportCompleted','ImportFailed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notifications_single_target",
                table: "user_notifications",
                sql: "num_nonnulls(target_form_record_id, target_upload_session_id, target_export_job_id, target_import_job_id) = 1");

            migrationBuilder.CreateIndex(
                name: "ix_import_duplicate_keys_job",
                table: "import_duplicate_keys",
                column: "import_job_id");

            migrationBuilder.CreateIndex(
                name: "IX_import_duplicate_keys_target_form_definition_id",
                table: "import_duplicate_keys",
                column: "target_form_definition_id");

            migrationBuilder.CreateIndex(
                name: "uq_import_duplicate_keys_mac",
                table: "import_duplicate_keys",
                columns: new[] { "tenant_id", "target_form_definition_id", "duplicate_key_kind_name", "duplicate_mac_key_version", "source_key_mac_hex" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "uq_import_duplicate_mac_keys_version",
                table: "import_duplicate_mac_keys",
                columns: new[] { "tenant_id", "duplicate_mac_key_version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_import_job_parts_job",
                table: "import_job_parts",
                columns: new[] { "import_job_id", "part_content_kind_name", "part_sequence_number", "part_created_on" });

            migrationBuilder.CreateIndex(
                name: "ix_import_job_parts_sweep",
                table: "import_job_parts",
                columns: new[] { "part_purged_on", "part_committed_on", "part_created_on" });

            migrationBuilder.CreateIndex(
                name: "IX_import_job_parts_tenant_id",
                table: "import_job_parts",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "uq_import_job_parts_attempt",
                table: "import_job_parts",
                column: "part_attempt_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_import_job_parts_committed_source",
                table: "import_job_parts",
                columns: new[] { "import_job_id", "part_sequence_number" },
                unique: true,
                filter: "part_content_kind_name = 'SourcePart' AND part_committed_on IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_import_job_rows_item_form_definition_id",
                table: "import_job_rows",
                column: "item_form_definition_id");

            migrationBuilder.CreateIndex(
                name: "IX_import_job_rows_tenant_id",
                table: "import_job_rows",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "uq_import_job_rows_ordinal",
                table: "import_job_rows",
                columns: new[] { "import_job_id", "item_ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_import_job_rows_path",
                table: "import_job_rows",
                columns: new[] { "import_job_id", "item_path" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_import_jobs_erasure",
                table: "import_jobs",
                column: "terminal_on",
                filter: "terminal_on IS NOT NULL AND artifacts_erased_on IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_import_jobs_requested_by_user_id",
                table: "import_jobs",
                column: "requested_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_import_jobs_requester",
                table: "import_jobs",
                columns: new[] { "tenant_id", "requested_by_user_id", "created_on", "import_job_id" },
                descending: new[] { false, false, true, true });

            migrationBuilder.CreateIndex(
                name: "ix_import_jobs_state",
                table: "import_jobs",
                columns: new[] { "import_job_state", "expires_on" });

            migrationBuilder.CreateIndex(
                name: "IX_import_jobs_target_form_definition_id",
                table: "import_jobs",
                column: "target_form_definition_id");

            migrationBuilder.CreateIndex(
                name: "IX_import_jobs_target_form_version_id",
                table: "import_jobs",
                column: "target_form_version_id");

            migrationBuilder.CreateIndex(
                name: "uq_import_jobs_idempotency",
                table: "import_jobs",
                columns: new[] { "tenant_id", "requested_by_user_id", "idempotency_key_digest" },
                unique: true);

            migrationBuilder.Sql(GuardSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DropGuardSql);

            migrationBuilder.DropTable(
                name: "import_duplicate_keys");

            migrationBuilder.DropTable(
                name: "import_duplicate_mac_keys");

            migrationBuilder.DropTable(
                name: "import_job_parts");

            migrationBuilder.DropTable(
                name: "import_job_rows");

            migrationBuilder.DropTable(
                name: "import_jobs");

            migrationBuilder.DropIndex(
                name: "uq_user_notifications_import",
                table: "user_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_notifications_import_target",
                table: "user_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_notifications_kind",
                table: "user_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_notifications_single_target",
                table: "user_notifications");

            migrationBuilder.DropColumn(
                name: "target_import_job_id",
                table: "user_notifications");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notifications_kind",
                table: "user_notifications",
                sql: "notification_kind_name IN ('ShareGranted','ShareScopeChanged','ShareRevoked','OwnershipReceived','UploadReady','UploadRejected','UploadFailed','ExportReady','ExportInvalidated')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notifications_single_target",
                table: "user_notifications",
                sql: "num_nonnulls(target_form_record_id, target_upload_session_id, target_export_job_id) = 1");
        }
    }
}
