using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC17MigrationImports : Migration
    {
        /// <summary>
        /// Phase C17 (OD-AI-15/16): schema-owned guards like the C13 import guards. <c>migration_import_jobs</c>: identity columns are immutable;
        /// every update strictly increases the revision; the state machine is forward-only (the same table as
        /// <c>MigrationImportJobStates.Transitions</c>; a same-state update only while not terminal); the verified package binding (source
        /// organization, intent, manifest digest, export job) is set once; <c>terminal_on</c> is set once. <c>migration_import_job_parts</c>:
        /// identity is immutable and a committed part never changes. <c>imported_record_revisions</c>: insert-only provenance (no UPDATE).
        /// The runtime grants are unchanged: no DELETE on any of them.
        /// </summary>
        private const string GuardSql = """
            CREATE FUNCTION public.migration_import_jobs_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.migration_import_job_id IS DISTINCT FROM OLD.migration_import_job_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.requested_by_user_id IS DISTINCT FROM OLD.requested_by_user_id OR NEW.idempotency_key_digest IS DISTINCT FROM OLD.idempotency_key_digest
                   OR NEW.created_on IS DISTINCT FROM OLD.created_on THEN
                    RAISE EXCEPTION 'MIGRATION_IMPORT_JOB_IDENTITY_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF NEW.migration_job_revision <= OLD.migration_job_revision THEN
                    RAISE EXCEPTION 'MIGRATION_IMPORT_JOB_REVISION_NOT_INCREASED' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.package_manifest_sha256 IS NOT NULL AND (
                       NEW.package_manifest_sha256 IS DISTINCT FROM OLD.package_manifest_sha256 OR NEW.source_organization_id IS DISTINCT FROM OLD.source_organization_id
                       OR NEW.package_intent_name IS DISTINCT FROM OLD.package_intent_name OR NEW.source_export_job_id IS DISTINCT FROM OLD.source_export_job_id
                       OR NEW.is_cross_organization IS DISTINCT FROM OLD.is_cross_organization OR NEW.package_byte_length IS DISTINCT FROM OLD.package_byte_length
                       OR NEW.received_part_count IS DISTINCT FROM OLD.received_part_count) THEN
                    RAISE EXCEPTION 'MIGRATION_IMPORT_JOB_PACKAGE_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.terminal_on IS NOT NULL THEN
                    RAISE EXCEPTION 'MIGRATION_IMPORT_JOB_TERMINAL' USING ERRCODE = 'check_violation';
                END IF;
                IF NEW.migration_job_state = OLD.migration_job_state THEN
                    RETURN NEW;
                END IF;
                IF (OLD.migration_job_state, NEW.migration_job_state) NOT IN (
                    ('Created','Verified'), ('Created','Failed'), ('Created','Cancelled'),
                    ('Verified','MappingApproved'), ('Verified','Failed'), ('Verified','Cancelled'),
                    ('MappingApproved','Verified'), ('MappingApproved','Running'), ('MappingApproved','Failed'), ('MappingApproved','Cancelled'),
                    ('Running','Completed'), ('Running','PartiallyCompleted'), ('Running','Failed'), ('Running','Cancelled')) THEN
                    RAISE EXCEPTION 'MIGRATION_IMPORT_JOB_TRANSITION_REFUSED' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;

            CREATE TRIGGER trg_migration_import_jobs_guard BEFORE UPDATE ON migration_import_jobs FOR EACH ROW EXECUTE FUNCTION public.migration_import_jobs_guard();

            CREATE FUNCTION public.migration_import_job_parts_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.migration_import_job_part_id IS DISTINCT FROM OLD.migration_import_job_part_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.migration_import_job_id IS DISTINCT FROM OLD.migration_import_job_id OR NEW.part_sequence_number IS DISTINCT FROM OLD.part_sequence_number
                   OR NEW.part_attempt_id IS DISTINCT FROM OLD.part_attempt_id OR NEW.storage_object_key IS DISTINCT FROM OLD.storage_object_key
                   OR NEW.part_created_on IS DISTINCT FROM OLD.part_created_on THEN
                    RAISE EXCEPTION 'MIGRATION_IMPORT_JOB_PART_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.part_committed_on IS NOT NULL AND to_jsonb(NEW) IS DISTINCT FROM to_jsonb(OLD) THEN
                    RAISE EXCEPTION 'MIGRATION_IMPORT_JOB_PART_COMMITTED_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;

            CREATE TRIGGER trg_migration_import_job_parts_guard BEFORE UPDATE ON migration_import_job_parts FOR EACH ROW EXECUTE FUNCTION public.migration_import_job_parts_guard();

            CREATE FUNCTION public.imported_record_revisions_insert_only_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                RAISE EXCEPTION 'IMPORTED_RECORD_REVISION_INSERT_ONLY' USING ERRCODE = 'check_violation';
            END
            $guard$;

            CREATE TRIGGER trg_imported_record_revisions_guard BEFORE UPDATE ON imported_record_revisions FOR EACH ROW EXECUTE FUNCTION public.imported_record_revisions_insert_only_guard();

            REVOKE ALL ON FUNCTION public.migration_import_jobs_guard() FROM PUBLIC;
            REVOKE ALL ON FUNCTION public.migration_import_job_parts_guard() FROM PUBLIC;
            REVOKE ALL ON FUNCTION public.imported_record_revisions_insert_only_guard() FROM PUBLIC;
            """;

        private const string DropGuardSql = "DROP TRIGGER IF EXISTS trg_imported_record_revisions_guard ON imported_record_revisions; DROP TRIGGER IF EXISTS trg_migration_import_job_parts_guard ON migration_import_job_parts; DROP TRIGGER IF EXISTS trg_migration_import_jobs_guard ON migration_import_jobs; DROP FUNCTION IF EXISTS public.imported_record_revisions_insert_only_guard(); DROP FUNCTION IF EXISTS public.migration_import_job_parts_guard(); DROP FUNCTION IF EXISTS public.migration_import_jobs_guard();";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "migration_import_jobs",
                columns: table => new
                {
                    migration_import_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    migration_job_state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    migration_job_revision = table.Column<long>(type: "bigint", nullable: false),
                    idempotency_key_digest = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    package_byte_length = table.Column<long>(type: "bigint", nullable: false),
                    received_part_count = table.Column<int>(type: "integer", nullable: false),
                    source_organization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_cross_organization = table.Column<bool>(type: "boolean", nullable: false),
                    package_intent_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    package_manifest_sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    source_export_job_id = table.Column<Guid>(type: "uuid", nullable: true),
                    package_form_count = table.Column<int>(type: "integer", nullable: false),
                    package_version_count = table.Column<int>(type: "integer", nullable: false),
                    package_record_count = table.Column<int>(type: "integer", nullable: false),
                    package_history_revision_count = table.Column<int>(type: "integer", nullable: false),
                    package_document_count = table.Column<int>(type: "integer", nullable: false),
                    identity_claim_count = table.Column<int>(type: "integer", nullable: false),
                    identity_mapping_json = table.Column<string>(type: "jsonb", nullable: true),
                    identity_mapping_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    identity_mapping_approved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    identity_mapping_approved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    approval_used_development_step_up = table.Column<bool>(type: "boolean", nullable: false),
                    migration_progress_json = table.Column<string>(type: "jsonb", nullable: true),
                    imported_form_count = table.Column<int>(type: "integer", nullable: false),
                    published_version_count = table.Column<int>(type: "integer", nullable: false),
                    imported_record_count = table.Column<int>(type: "integer", nullable: false),
                    imported_revision_count = table.Column<int>(type: "integer", nullable: false),
                    applied_owner_count = table.Column<int>(type: "integer", nullable: false),
                    ignored_claim_count = table.Column<int>(type: "integer", nullable: false),
                    failed_item_count = table.Column<int>(type: "integer", nullable: false),
                    skipped_document_count = table.Column<int>(type: "integer", nullable: false),
                    last_error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    job_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    terminal_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_migration_import_jobs", x => x.migration_import_job_id);
                    table.CheckConstraint("ck_migration_import_jobs_approval", "migration_job_state NOT IN ('MappingApproved','Running','Completed','PartiallyCompleted') OR (identity_mapping_approved_on IS NOT NULL AND identity_mapping_digest_hex IS NOT NULL)");
                    table.CheckConstraint("ck_migration_import_jobs_code", "last_error_code IS NULL OR last_error_code ~ '^[A-Z0-9_]{1,64}$'");
                    table.CheckConstraint("ck_migration_import_jobs_counts", "migration_job_revision >= 1 AND package_byte_length >= 0 AND received_part_count >= 0 AND package_form_count >= 0 AND package_version_count >= 0 AND package_record_count >= 0 AND package_history_revision_count >= 0 AND package_document_count >= 0 AND identity_claim_count >= 0 AND imported_form_count >= 0 AND published_version_count >= 0 AND imported_record_count >= 0 AND imported_revision_count >= 0 AND applied_owner_count >= 0 AND ignored_claim_count >= 0 AND failed_item_count >= 0 AND skipped_document_count >= 0");
                    table.CheckConstraint("ck_migration_import_jobs_digests", "idempotency_key_digest ~ '^[0-9a-f]{64}$' AND (package_manifest_sha256 IS NULL OR package_manifest_sha256 ~ '^[0-9a-f]{64}$') AND (identity_mapping_digest_hex IS NULL OR identity_mapping_digest_hex ~ '^[0-9a-f]{64}$')");
                    table.CheckConstraint("ck_migration_import_jobs_intent", "package_intent_name IS NULL OR package_intent_name IN ('MigrationPackage','FullTenantAuthorized')");
                    table.CheckConstraint("ck_migration_import_jobs_state", "migration_job_state IN ('Created','Verified','MappingApproved','Running','Completed','PartiallyCompleted','Failed','Cancelled')");
                    table.CheckConstraint("ck_migration_import_jobs_terminal", "(migration_job_state IN ('Completed','PartiallyCompleted','Failed','Cancelled')) = (terminal_on IS NOT NULL)");
                    table.CheckConstraint("ck_migration_import_jobs_verified", "migration_job_state IN ('Created','Failed','Cancelled') OR (source_organization_id IS NOT NULL AND package_manifest_sha256 IS NOT NULL AND package_intent_name IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_migration_import_jobs_requester",
                        column: x => x.requested_by_user_id,
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_migration_import_jobs_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "imported_record_revisions",
                columns: table => new
                {
                    imported_record_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_revision = table.Column<long>(type: "bigint", nullable: false),
                    committed_operation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    migration_import_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_content_revision = table.Column<long>(type: "bigint", nullable: false),
                    source_actor_kind_name = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    source_actor_principal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    mapped_actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_accepted_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    imported_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    imported_by_user_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_imported_record_revisions", x => x.imported_record_revision_id);
                    table.CheckConstraint("ck_imported_record_revisions_actor_kind", "source_actor_kind_name IN ('User','ProtectionMigration','Unknown')");
                    table.CheckConstraint("ck_imported_record_revisions_revisions", "content_revision >= 1 AND source_content_revision >= 1");
                    table.ForeignKey(
                        name: "fk_imported_record_revisions_job",
                        column: x => x.migration_import_job_id,
                        principalTable: "migration_import_jobs",
                        principalColumn: "migration_import_job_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_imported_record_revisions_record",
                        column: x => x.form_record_id,
                        principalTable: "form_records",
                        principalColumn: "form_record_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_imported_record_revisions_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "migration_import_job_parts",
                columns: table => new
                {
                    migration_import_job_part_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    migration_import_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    part_sequence_number = table.Column<int>(type: "integer", nullable: false),
                    part_attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_object_key = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    wrapped_data_key_bytes = table.Column<byte[]>(type: "bytea", nullable: true),
                    encryption_key_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ciphertext_byte_length = table.Column<long>(type: "bigint", nullable: false),
                    plaintext_byte_length = table.Column<long>(type: "bigint", nullable: false),
                    ciphertext_sha256_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    part_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    part_committed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_migration_import_job_parts", x => x.migration_import_job_part_id);
                    table.CheckConstraint("ck_migration_import_job_parts_committed", "part_committed_on IS NULL OR (wrapped_data_key_bytes IS NOT NULL AND encryption_key_reference IS NOT NULL AND ciphertext_sha256_hex ~ '^[0-9a-f]{64}$')");
                    table.CheckConstraint("ck_migration_import_job_parts_sizes", "part_sequence_number >= 1 AND ciphertext_byte_length >= 0 AND plaintext_byte_length >= 0");
                    table.ForeignKey(
                        name: "fk_migration_import_job_parts_job",
                        column: x => x.migration_import_job_id,
                        principalTable: "migration_import_jobs",
                        principalColumn: "migration_import_job_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_migration_import_job_parts_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_imported_record_revisions_job",
                table: "imported_record_revisions",
                columns: new[] { "tenant_id", "migration_import_job_id" });

            migrationBuilder.CreateIndex(
                name: "IX_imported_record_revisions_migration_import_job_id",
                table: "imported_record_revisions",
                column: "migration_import_job_id");

            migrationBuilder.CreateIndex(
                name: "uq_imported_record_revisions_revision",
                table: "imported_record_revisions",
                columns: new[] { "form_record_id", "content_revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_migration_import_job_parts_tenant_id",
                table: "migration_import_job_parts",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "uq_migration_import_job_parts_attempt",
                table: "migration_import_job_parts",
                columns: new[] { "migration_import_job_id", "part_sequence_number", "part_attempt_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_migration_import_job_parts_object",
                table: "migration_import_job_parts",
                column: "storage_object_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_migration_import_jobs_requested_by_user_id",
                table: "migration_import_jobs",
                column: "requested_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_migration_import_jobs_requester",
                table: "migration_import_jobs",
                columns: new[] { "tenant_id", "requested_by_user_id", "created_on", "migration_import_job_id" },
                descending: new[] { false, false, true, true });

            migrationBuilder.CreateIndex(
                name: "uq_migration_import_jobs_idempotency",
                table: "migration_import_jobs",
                columns: new[] { "tenant_id", "requested_by_user_id", "idempotency_key_digest" },
                unique: true);

            migrationBuilder.Sql(GuardSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DropGuardSql);

            migrationBuilder.DropTable(
                name: "imported_record_revisions");

            migrationBuilder.DropTable(
                name: "migration_import_job_parts");

            migrationBuilder.DropTable(
                name: "migration_import_jobs");
        }
    }
}
