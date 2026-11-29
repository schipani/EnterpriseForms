using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC12ExportJobs : Migration
    {
        /// <summary>
        /// Phase C12 WP2 (WP-0 §3.6, §5): schema-owned guards. <c>export_jobs</c>: the state machine is forward-only (the same table as
        /// <c>ExportJobStates.Transitions</c>; a same-state update only while not terminal), identity and request columns are immutable,
        /// the Authority authorization id is set once, the expiry hints (generation deadline, scope expiry, artifact expiry) are set once
        /// (C12 review finding 14) and the revision never decreases. <c>export_job_parts</c>: identity is immutable; a part
        /// is committed once; a committed part changes only by purge (wrapped key erased, purge time set). <c>export_job_records</c>: only the
        /// part id may change, once. The runtime role cannot alter or drop these functions (G08); a database administrator still can, and is
        /// detected by the Authority-held digests (AC-C12-15).
        /// </summary>
        private const string GuardSql = """
            CREATE FUNCTION public.export_jobs_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.export_job_id IS DISTINCT FROM OLD.export_job_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.requested_by_user_id IS DISTINCT FROM OLD.requested_by_user_id OR NEW.idempotency_key_text IS DISTINCT FROM OLD.idempotency_key_text
                   OR NEW.request_digest_hex IS DISTINCT FROM OLD.request_digest_hex OR NEW.export_intent_name IS DISTINCT FROM OLD.export_intent_name
                   OR NEW.export_format_name IS DISTINCT FROM OLD.export_format_name OR NEW.export_scope_kind_name IS DISTINCT FROM OLD.export_scope_kind_name
                   OR NEW.scope_form_definition_id IS DISTINCT FROM OLD.scope_form_definition_id OR NEW.requested_form_record_ids IS DISTINCT FROM OLD.requested_form_record_ids
                   OR NEW.selected_field_definition_ids IS DISTINCT FROM OLD.selected_field_definition_ids OR NEW.documents_included IS DISTINCT FROM OLD.documents_included
                   OR NEW.related_records_included IS DISTINCT FROM OLD.related_records_included OR NEW.presentation_iana_time_zone_id IS DISTINCT FROM OLD.presentation_iana_time_zone_id
                   OR NEW.created_on IS DISTINCT FROM OLD.created_on THEN
                    RAISE EXCEPTION 'EXPORT_JOB_IDENTITY_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.authority_export_authorization_id IS NOT NULL AND NEW.authority_export_authorization_id IS DISTINCT FROM OLD.authority_export_authorization_id
                   OR OLD.scope_digest_hex IS NOT NULL AND NEW.scope_digest_hex IS DISTINCT FROM OLD.scope_digest_hex
                   OR OLD.record_set_digest_hex IS NOT NULL AND NEW.record_set_digest_hex IS DISTINCT FROM OLD.record_set_digest_hex THEN
                    RAISE EXCEPTION 'EXPORT_JOB_AUTHORIZATION_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.generation_deadline_on IS NOT NULL AND NEW.generation_deadline_on IS DISTINCT FROM OLD.generation_deadline_on
                   OR OLD.scope_expires_on IS NOT NULL AND NEW.scope_expires_on IS DISTINCT FROM OLD.scope_expires_on
                   OR OLD.expires_on IS NOT NULL AND NEW.expires_on IS DISTINCT FROM OLD.expires_on THEN
                    RAISE EXCEPTION 'EXPORT_JOB_EXPIRY_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF NEW.job_revision_number < OLD.job_revision_number THEN
                    RAISE EXCEPTION 'EXPORT_JOB_REVISION_LOWERED' USING ERRCODE = 'check_violation';
                END IF;
                IF NEW.export_job_state = OLD.export_job_state THEN
                    IF OLD.export_job_state IN ('Cancelled','Failed','Invalidated','Expired') AND (NEW.job_revision_number <> OLD.job_revision_number OR NEW.terminal_on IS DISTINCT FROM OLD.terminal_on) THEN
                        RAISE EXCEPTION 'EXPORT_JOB_TERMINAL' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END IF;
                IF (OLD.export_job_state, NEW.export_job_state) NOT IN (
                    ('Admitted','Generating'), ('Admitted','Failed'), ('Admitted','Cancelled'), ('Admitted','Invalidated'), ('Admitted','Expired'),
                    ('Generating','Publishing'), ('Generating','Failed'), ('Generating','Cancelled'), ('Generating','Invalidated'), ('Generating','Expired'),
                    ('Publishing','Ready'), ('Publishing','Failed'), ('Publishing','Cancelled'), ('Publishing','Invalidated'), ('Publishing','Expired'),
                    ('Ready','Cancelled'), ('Ready','Invalidated'), ('Ready','Expired'),
                    ('Failed','Generating')) THEN
                    RAISE EXCEPTION 'EXPORT_JOB_TRANSITION_REFUSED' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;

            CREATE TRIGGER trg_export_jobs_guard BEFORE UPDATE ON export_jobs FOR EACH ROW EXECUTE FUNCTION public.export_jobs_guard();

            CREATE FUNCTION public.export_job_parts_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.export_job_part_id IS DISTINCT FROM OLD.export_job_part_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.export_job_id IS DISTINCT FROM OLD.export_job_id
                   OR NEW.part_sequence_number IS DISTINCT FROM OLD.part_sequence_number OR NEW.part_attempt_id IS DISTINCT FROM OLD.part_attempt_id
                   OR NEW.part_content_kind_name IS DISTINCT FROM OLD.part_content_kind_name OR NEW.storage_object_key IS DISTINCT FROM OLD.storage_object_key
                   OR NEW.encryption_key_reference IS DISTINCT FROM OLD.encryption_key_reference OR NEW.ciphertext_byte_length IS DISTINCT FROM OLD.ciphertext_byte_length
                   OR NEW.plaintext_byte_length IS DISTINCT FROM OLD.plaintext_byte_length OR NEW.plaintext_sha256_hex IS DISTINCT FROM OLD.plaintext_sha256_hex
                   OR NEW.ciphertext_sha256_hex IS DISTINCT FROM OLD.ciphertext_sha256_hex OR NEW.part_created_on IS DISTINCT FROM OLD.part_created_on THEN
                    RAISE EXCEPTION 'EXPORT_JOB_PART_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.part_committed_on IS NOT NULL AND NEW.part_committed_on IS DISTINCT FROM OLD.part_committed_on
                   OR OLD.part_purged_on IS NOT NULL AND (NEW.part_purged_on IS DISTINCT FROM OLD.part_purged_on OR NEW.part_committed_on IS DISTINCT FROM OLD.part_committed_on)
                   OR NEW.wrapped_data_key_bytes IS DISTINCT FROM OLD.wrapped_data_key_bytes AND NEW.wrapped_data_key_bytes IS NOT NULL THEN
                    RAISE EXCEPTION 'EXPORT_JOB_PART_TRANSITION_REFUSED' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;

            CREATE TRIGGER trg_export_job_parts_guard BEFORE UPDATE ON export_job_parts FOR EACH ROW EXECUTE FUNCTION public.export_job_parts_guard();

            CREATE FUNCTION public.export_job_records_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.export_job_record_id IS DISTINCT FROM OLD.export_job_record_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.export_job_id IS DISTINCT FROM OLD.export_job_id
                   OR NEW.form_record_id IS DISTINCT FROM OLD.form_record_id OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id
                   OR NEW.parent_form_record_id IS DISTINCT FROM OLD.parent_form_record_id OR NEW.record_sequence_number IS DISTINCT FROM OLD.record_sequence_number
                   OR NEW.exported_committed_operation_id IS DISTINCT FROM OLD.exported_committed_operation_id OR NEW.exported_content_revision IS DISTINCT FROM OLD.exported_content_revision
                   OR OLD.export_job_part_id IS NOT NULL AND NEW.export_job_part_id IS DISTINCT FROM OLD.export_job_part_id THEN
                    RAISE EXCEPTION 'EXPORT_JOB_RECORD_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;

            CREATE TRIGGER trg_export_job_records_guard BEFORE UPDATE ON export_job_records FOR EACH ROW EXECUTE FUNCTION public.export_job_records_guard();

            REVOKE ALL ON FUNCTION public.export_jobs_guard() FROM PUBLIC;
            REVOKE ALL ON FUNCTION public.export_job_parts_guard() FROM PUBLIC;
            REVOKE ALL ON FUNCTION public.export_job_records_guard() FROM PUBLIC;
            """;

        private const string DropGuardSql = "DROP TRIGGER IF EXISTS trg_export_job_records_guard ON export_job_records; DROP TRIGGER IF EXISTS trg_export_job_parts_guard ON export_job_parts; DROP TRIGGER IF EXISTS trg_export_jobs_guard ON export_jobs; DROP FUNCTION IF EXISTS public.export_job_records_guard(); DROP FUNCTION IF EXISTS public.export_job_parts_guard(); DROP FUNCTION IF EXISTS public.export_jobs_guard();";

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
                name: "target_export_job_id",
                table: "user_notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "export_jobs",
                columns: table => new
                {
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_intent_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    export_format_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    export_scope_kind_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    scope_form_definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    selected_field_definition_ids = table.Column<string>(type: "jsonb", nullable: true),
                    requested_form_record_ids = table.Column<string>(type: "jsonb", nullable: true),
                    documents_included = table.Column<bool>(type: "boolean", nullable: false),
                    related_records_included = table.Column<bool>(type: "boolean", nullable: false),
                    presentation_iana_time_zone_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    scope_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    record_set_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    idempotency_key_text = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    request_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    authority_export_authorization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    export_job_state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    job_revision_number = table.Column<long>(type: "bigint", nullable: false),
                    job_lease_owner_text = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    job_lease_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    total_record_count = table.Column<int>(type: "integer", nullable: false),
                    processed_record_count = table.Column<int>(type: "integer", nullable: false),
                    publication_cursor_number = table.Column<int>(type: "integer", nullable: false),
                    committed_part_count = table.Column<int>(type: "integer", nullable: false),
                    artifact_plaintext_bytes = table.Column<long>(type: "bigint", nullable: false),
                    exported_document_count = table.Column<int>(type: "integer", nullable: false),
                    manifest_sha256_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    last_error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    consecutive_failure_count = table.Column<int>(type: "integer", nullable: false),
                    invalidation_reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    generation_deadline_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    scope_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ready_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    terminal_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    job_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_export_jobs", x => x.export_job_id);
                    table.CheckConstraint("ck_export_jobs_codes", "(last_error_code IS NULL OR last_error_code ~ '^[A-Z0-9_]{1,64}$') AND (invalidation_reason_code IS NULL OR invalidation_reason_code ~ '^[A-Z0-9_]{1,64}$')");
                    table.CheckConstraint("ck_export_jobs_counts", "job_revision_number >= 1 AND total_record_count >= 0 AND processed_record_count BETWEEN 0 AND total_record_count AND publication_cursor_number BETWEEN 0 AND total_record_count AND committed_part_count >= 0 AND artifact_plaintext_bytes >= 0 AND exported_document_count >= 0 AND consecutive_failure_count >= 0");
                    table.CheckConstraint("ck_export_jobs_digests", "(scope_digest_hex IS NULL OR scope_digest_hex ~ '^[0-9a-f]{64}$') AND (record_set_digest_hex IS NULL OR record_set_digest_hex ~ '^[0-9a-f]{64}$') AND request_digest_hex ~ '^[0-9a-f]{64}$' AND (manifest_sha256_hex IS NULL OR manifest_sha256_hex ~ '^[0-9a-f]{64}$')");
                    table.CheckConstraint("ck_export_jobs_format", "export_format_name IN ('JsonArchive','Csv')");
                    table.CheckConstraint("ck_export_jobs_intent", "export_intent_name = 'AuthorizedProjection'");
                    table.CheckConstraint("ck_export_jobs_ready", "export_job_state <> 'Ready' OR (ready_on IS NOT NULL AND expires_on IS NOT NULL AND manifest_sha256_hex IS NOT NULL)");
                    table.CheckConstraint("ck_export_jobs_scope", "(export_scope_kind_name = 'Form') = (scope_form_definition_id IS NOT NULL)");
                    table.CheckConstraint("ck_export_jobs_scope_kind", "export_scope_kind_name IN ('Form','RecordList')");
                    table.CheckConstraint("ck_export_jobs_state", "export_job_state IN ('Admitted','Generating','Publishing','Ready','Cancelled','Failed','Invalidated','Expired')");
                    table.CheckConstraint("ck_export_jobs_terminal", "(export_job_state IN ('Cancelled','Failed','Invalidated','Expired')) = (terminal_on IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_export_jobs_requester",
                        column: x => x.requested_by_user_id,
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_export_jobs_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "export_job_parts",
                columns: table => new
                {
                    export_job_part_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    part_sequence_number = table.Column<int>(type: "integer", nullable: false),
                    part_attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    part_content_kind_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    storage_object_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    wrapped_data_key_bytes = table.Column<byte[]>(type: "bytea", nullable: true),
                    encryption_key_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ciphertext_byte_length = table.Column<long>(type: "bigint", nullable: false),
                    plaintext_byte_length = table.Column<long>(type: "bigint", nullable: false),
                    plaintext_sha256_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    ciphertext_sha256_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    part_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    part_committed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    part_purged_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_export_job_parts", x => x.export_job_part_id);
                    table.CheckConstraint("ck_export_job_parts_committed", "part_committed_on IS NULL OR (ciphertext_sha256_hex IS NOT NULL AND encryption_key_reference IS NOT NULL AND (wrapped_data_key_bytes IS NOT NULL OR part_purged_on IS NOT NULL))");
                    table.CheckConstraint("ck_export_job_parts_digests", "(plaintext_sha256_hex IS NULL OR plaintext_sha256_hex ~ '^[0-9a-f]{64}$') AND (ciphertext_sha256_hex IS NULL OR ciphertext_sha256_hex ~ '^[0-9a-f]{64}$')");
                    table.CheckConstraint("ck_export_job_parts_kind", "part_content_kind_name IN ('Entries','Index','Layouts','Manifest')");
                    table.CheckConstraint("ck_export_job_parts_purged", "part_purged_on IS NULL OR wrapped_data_key_bytes IS NULL");
                    table.CheckConstraint("ck_export_job_parts_sequence", "part_sequence_number >= 1 AND ciphertext_byte_length >= 0 AND plaintext_byte_length >= 0");
                    table.ForeignKey(
                        name: "fk_export_job_parts_job",
                        column: x => x.export_job_id,
                        principalTable: "export_jobs",
                        principalColumn: "export_job_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_export_job_parts_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "export_job_records",
                columns: table => new
                {
                    export_job_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_form_record_id = table.Column<Guid>(type: "uuid", nullable: true),
                    record_sequence_number = table.Column<int>(type: "integer", nullable: false),
                    exported_committed_operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    exported_content_revision = table.Column<long>(type: "bigint", nullable: false),
                    export_job_part_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_export_job_records", x => x.export_job_record_id);
                    table.CheckConstraint("ck_export_job_records_sequence", "record_sequence_number >= 1 AND exported_content_revision >= 1");
                    table.ForeignKey(
                        name: "fk_export_job_records_job",
                        column: x => x.export_job_id,
                        principalTable: "export_jobs",
                        principalColumn: "export_job_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_export_job_records_part",
                        column: x => x.export_job_part_id,
                        principalTable: "export_job_parts",
                        principalColumn: "export_job_part_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_export_job_records_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "uq_user_notifications_export",
                table: "user_notifications",
                columns: new[] { "tenant_id", "recipient_user_id", "notification_kind_name", "target_export_job_id" },
                unique: true,
                filter: "target_export_job_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notifications_export_target",
                table: "user_notifications",
                sql: "(notification_kind_name IN ('ExportReady','ExportInvalidated')) = (target_export_job_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notifications_kind",
                table: "user_notifications",
                sql: "notification_kind_name IN ('ShareGranted','ShareScopeChanged','ShareRevoked','OwnershipReceived','UploadReady','UploadRejected','UploadFailed','ExportReady','ExportInvalidated')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notifications_single_target",
                table: "user_notifications",
                sql: "num_nonnulls(target_form_record_id, target_upload_session_id, target_export_job_id) = 1");

            migrationBuilder.CreateIndex(
                name: "ix_export_job_parts_sweep",
                table: "export_job_parts",
                columns: new[] { "part_purged_on", "part_committed_on", "part_created_on" });

            migrationBuilder.CreateIndex(
                name: "IX_export_job_parts_tenant_id",
                table: "export_job_parts",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "uq_export_job_parts_attempt",
                table: "export_job_parts",
                column: "part_attempt_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_export_job_parts_committed",
                table: "export_job_parts",
                columns: new[] { "export_job_id", "part_sequence_number" },
                unique: true,
                filter: "part_committed_on IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_export_job_records_export_job_part_id",
                table: "export_job_records",
                column: "export_job_part_id");

            migrationBuilder.CreateIndex(
                name: "IX_export_job_records_tenant_id",
                table: "export_job_records",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "uq_export_job_records_record",
                table: "export_job_records",
                columns: new[] { "export_job_id", "form_record_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_export_job_records_sequence",
                table: "export_job_records",
                columns: new[] { "export_job_id", "record_sequence_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_export_jobs_requested_by_user_id",
                table: "export_jobs",
                column: "requested_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_export_jobs_requester",
                table: "export_jobs",
                columns: new[] { "tenant_id", "requested_by_user_id", "created_on", "export_job_id" });

            migrationBuilder.CreateIndex(
                name: "ix_export_jobs_state",
                table: "export_jobs",
                columns: new[] { "export_job_state", "expires_on" });

            migrationBuilder.CreateIndex(
                name: "uq_export_jobs_idempotency",
                table: "export_jobs",
                columns: new[] { "tenant_id", "requested_by_user_id", "idempotency_key_text" },
                unique: true);

            migrationBuilder.Sql(GuardSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DropGuardSql);

            migrationBuilder.DropTable(
                name: "export_job_records");

            migrationBuilder.DropTable(
                name: "export_job_parts");

            migrationBuilder.DropTable(
                name: "export_jobs");

            migrationBuilder.DropIndex(
                name: "uq_user_notifications_export",
                table: "user_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_notifications_export_target",
                table: "user_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_notifications_kind",
                table: "user_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_notifications_single_target",
                table: "user_notifications");

            migrationBuilder.DropColumn(
                name: "target_export_job_id",
                table: "user_notifications");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notifications_kind",
                table: "user_notifications",
                sql: "notification_kind_name IN ('ShareGranted','ShareScopeChanged','ShareRevoked','OwnershipReceived','UploadReady','UploadRejected','UploadFailed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_notifications_single_target",
                table: "user_notifications",
                sql: "num_nonnulls(target_form_record_id, target_upload_session_id) = 1");
        }
    }
}
