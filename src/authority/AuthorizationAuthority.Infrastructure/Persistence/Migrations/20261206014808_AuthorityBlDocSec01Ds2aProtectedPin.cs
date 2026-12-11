using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityBlDocSec01Ds2aProtectedPin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_document_security_registration_revision",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "key_proven_on",
                schema: "authority",
                table: "integrity_key_registrations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "provider_key_version_reference",
                schema: "authority",
                table: "integrity_key_registrations",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "registered_by_content_change_operation_id",
                schema: "authority",
                table: "document_security_registrations",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<long>(
                name: "pin_credential_revision",
                schema: "authority",
                table: "document_security_registrations",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "pin_hash_parameters_version",
                schema: "authority",
                table: "document_security_registrations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "pin_hash_salt",
                schema: "authority",
                table: "document_security_registrations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "pin_protection_key_version",
                schema: "authority",
                table: "document_security_registrations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pin_protection_key_version_reference",
                schema: "authority",
                table: "document_security_registrations",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "pin_protection_lineage_id",
                schema: "authority",
                table: "document_security_registrations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pin_protection_state_name",
                schema: "authority",
                table: "document_security_registrations",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "pin_secret_verifier",
                schema: "authority",
                table: "document_security_registrations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "registered_by_security_command_id",
                schema: "authority",
                table: "document_security_registrations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "registration_modified_on",
                schema: "authority",
                table: "document_security_registrations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "bound_pin_credential_revision",
                schema: "authority",
                table: "document_attachment_intents",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "pending_pin_credential_revision",
                schema: "authority",
                table: "document_attachment_intents",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "pending_pin_hash_parameters_version",
                schema: "authority",
                table: "document_attachment_intents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "pending_pin_hash_salt",
                schema: "authority",
                table: "document_attachment_intents",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "pending_pin_protection_key_version",
                schema: "authority",
                table: "document_attachment_intents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pending_pin_protection_key_version_reference",
                schema: "authority",
                table: "document_attachment_intents",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "pending_pin_protection_lineage_id",
                schema: "authority",
                table: "document_attachment_intents",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "pending_pin_secret_verifier",
                schema: "authority",
                table: "document_attachment_intents",
                type: "bytea",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "document_access_unlocks",
                schema: "authority",
                columns: table => new
                {
                    document_access_unlock_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_attachment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    authority_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    authenticated_session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unlock_authorization_revision = table.Column<long>(type: "bigint", nullable: false),
                    unlock_pin_credential_revision = table.Column<long>(type: "bigint", nullable: false),
                    unlock_registration_revision = table.Column<long>(type: "bigint", nullable: false),
                    unlock_record_challenge_policy_version = table.Column<long>(type: "bigint", nullable: false),
                    unlock_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    unlock_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    unlock_revoked_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    unlock_revocation_reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_access_unlocks", x => x.document_access_unlock_id);
                    table.CheckConstraint("ck_document_access_unlock_expiry", "unlock_expires_on > unlock_created_on AND unlock_expires_on <= unlock_created_on + interval '30 minutes'");
                    table.CheckConstraint("ck_document_access_unlock_revisions", "unlock_authorization_revision >= 0 AND unlock_pin_credential_revision >= 1 AND unlock_registration_revision >= 1 AND unlock_record_challenge_policy_version >= 0");
                    table.CheckConstraint("ck_document_access_unlock_revocation", "(unlock_revoked_on IS NULL AND unlock_revocation_reason IS NULL) OR (unlock_revoked_on IS NOT NULL AND unlock_revocation_reason IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_document_access_unlock_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_document_access_unlock_session",
                        column: x => x.authenticated_session_id,
                        principalSchema: "authority",
                        principalTable: "authenticated_sessions",
                        principalColumn: "authenticated_session_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "document_pin_attempts",
                schema: "authority",
                columns: table => new
                {
                    document_pin_attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_scope_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    authority_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pin_protection_lineage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_window_started_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    attempt_failure_count = table.Column<int>(type: "integer", nullable: false),
                    attempt_last_failure_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempt_lockout_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    user_document_blocked_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    alert_last_raised_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempt_last_reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    attempt_row_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_pin_attempts", x => x.document_pin_attempt_id);
                    table.CheckConstraint("ck_document_pin_attempt_alert", "alert_last_raised_on IS NULL OR attempt_scope_name = 'DocumentAllUsersAlert'");
                    table.CheckConstraint("ck_document_pin_attempt_block", "user_document_blocked_on IS NULL OR attempt_scope_name = 'UserDocumentConsecutive'");
                    table.CheckConstraint("ck_document_pin_attempt_count", "attempt_failure_count >= 0");
                    table.CheckConstraint("ck_document_pin_attempt_scope", "attempt_scope_name IN ('UserDocumentWindow','UserDocumentConsecutive','UserOrganizationWindow','UserOrganizationVerifyRequests','DocumentAllUsersAlert','UserPinCreationWindow','OrganizationPinCreationWindow')");
                    table.ForeignKey(
                        name: "fk_document_pin_attempt_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_document_security_registration_lineage",
                schema: "authority",
                table: "document_security_registrations",
                columns: new[] { "organization_id", "pin_protection_lineage_id" },
                filter: "pin_protection_lineage_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_security_registration_origin",
                schema: "authority",
                table: "document_security_registrations",
                sql: "(registered_by_content_change_operation_id IS NOT NULL AND registered_by_security_command_id IS NULL AND registered_on_content_revision >= 1) OR (registered_by_content_change_operation_id IS NULL AND registered_by_security_command_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_security_registration_pin",
                schema: "authority",
                table: "document_security_registrations",
                sql: "COALESCE((pin_protection_state_name IS NULL AND pin_protection_lineage_id IS NULL AND pin_secret_verifier IS NULL AND pin_hash_salt IS NULL AND pin_hash_parameters_version IS NULL AND pin_protection_key_version IS NULL AND pin_protection_key_version_reference IS NULL AND pin_credential_revision = 0 AND document_security_level <> 'Protected') OR (pin_protection_state_name = 'Active' AND document_security_level = 'Protected' AND pin_protection_lineage_id IS NOT NULL AND octet_length(pin_secret_verifier) = 32 AND octet_length(pin_hash_salt) = 16 AND pin_hash_parameters_version >= 1 AND pin_protection_key_version >= 1 AND pin_credential_revision >= 1) OR (pin_protection_state_name = 'PinResetRequired' AND document_security_level = 'Protected' AND pin_protection_lineage_id IS NOT NULL AND pin_credential_revision >= 1) OR (pin_protection_state_name = 'Removed' AND document_security_level = 'Secured' AND pin_protection_lineage_id IS NOT NULL AND pin_secret_verifier IS NULL AND pin_hash_salt IS NULL AND pin_hash_parameters_version IS NULL AND pin_protection_key_version IS NULL AND pin_protection_key_version_reference IS NULL AND pin_credential_revision >= 1), false)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_security_registration_revision",
                schema: "authority",
                table: "document_security_registrations",
                sql: "registration_revision >= 1 AND registered_on_content_revision >= 0 AND pin_credential_revision >= 0");

            migrationBuilder.CreateIndex(
                name: "ix_document_attachment_intent_record",
                schema: "authority",
                table: "document_attachment_intents",
                columns: new[] { "organization_id", "form_record_id", "intent_state_name" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_attachment_intent_bound_pin_revision",
                schema: "authority",
                table: "document_attachment_intents",
                sql: "bound_pin_credential_revision IS NULL OR bound_pin_credential_revision >= 1");

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_attachment_intent_pending_pin",
                schema: "authority",
                table: "document_attachment_intents",
                sql: "COALESCE((pending_pin_protection_lineage_id IS NULL AND pending_pin_secret_verifier IS NULL AND pending_pin_hash_salt IS NULL AND pending_pin_hash_parameters_version IS NULL AND pending_pin_protection_key_version IS NULL AND pending_pin_protection_key_version_reference IS NULL AND pending_pin_credential_revision IS NULL) OR (intent_state_name = 'Open' AND intended_document_security_level = 'Protected' AND pending_pin_protection_lineage_id IS NOT NULL AND octet_length(pending_pin_secret_verifier) = 32 AND octet_length(pending_pin_hash_salt) = 16 AND pending_pin_hash_parameters_version >= 1 AND pending_pin_protection_key_version >= 1 AND (pending_pin_credential_revision IS NULL OR pending_pin_credential_revision >= 1)), false)");

            migrationBuilder.CreateIndex(
                name: "ix_document_access_unlock_lookup",
                schema: "authority",
                table: "document_access_unlocks",
                columns: new[] { "organization_id", "file_attachment_id", "authority_user_id", "authenticated_session_id" });

            migrationBuilder.CreateIndex(
                name: "ix_document_access_unlock_org",
                schema: "authority",
                table: "document_access_unlocks",
                columns: new[] { "organization_id", "unlock_revoked_on" });

            migrationBuilder.CreateIndex(
                name: "ix_document_access_unlock_session",
                schema: "authority",
                table: "document_access_unlocks",
                column: "authenticated_session_id");

            migrationBuilder.CreateIndex(
                name: "ix_document_pin_attempt_lineage",
                schema: "authority",
                table: "document_pin_attempts",
                columns: new[] { "organization_id", "pin_protection_lineage_id" });

            migrationBuilder.CreateIndex(
                name: "uq_document_pin_attempt_scope",
                schema: "authority",
                table: "document_pin_attempts",
                columns: new[] { "organization_id", "attempt_scope_name", "authority_user_id", "pin_protection_lineage_id" },
                unique: true);

            // BL-DOCSEC-01 DS-2a (§5.1, §5.2): the intent guard also freezes the bound credential revision and the pending verifier (purged only on close).
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_document_attachment_intent_transition() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.intent_state_name <> 'Open' THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a % document intent is final', OLD.intent_state_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.document_attachment_intent_id IS DISTINCT FROM OLD.document_attachment_intent_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.form_record_id IS DISTINCT FROM OLD.form_record_id
                       OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id
                       OR NEW.field_definition_id IS DISTINCT FROM OLD.field_definition_id
                       OR NEW.file_attachment_id IS DISTINCT FROM OLD.file_attachment_id
                       OR NEW.intent_kind_name IS DISTINCT FROM OLD.intent_kind_name
                       OR NEW.upload_session_reference IS DISTINCT FROM OLD.upload_session_reference
                       OR NEW.intended_document_security_level IS DISTINCT FROM OLD.intended_document_security_level
                       OR NEW.intent_creator_user_id IS DISTINCT FROM OLD.intent_creator_user_id
                       OR NEW.declared_content_size_bytes IS DISTINCT FROM OLD.declared_content_size_bytes
                       OR NEW.intent_token_digest IS DISTINCT FROM OLD.intent_token_digest
                       OR NEW.replaced_attachment_version_number IS DISTINCT FROM OLD.replaced_attachment_version_number
                       OR NEW.restore_source_file_attachment_id IS DISTINCT FROM OLD.restore_source_file_attachment_id
                       OR NEW.restore_source_attachment_version_number IS DISTINCT FROM OLD.restore_source_attachment_version_number
                       OR NEW.import_authorization_id IS DISTINCT FROM OLD.import_authorization_id
                       OR NEW.import_manifest_digest IS DISTINCT FROM OLD.import_manifest_digest
                       OR NEW.import_attachment_ordinal IS DISTINCT FROM OLD.import_attachment_ordinal
                       OR NEW.import_binding_basis_name IS DISTINCT FROM OLD.import_binding_basis_name
                       OR NEW.intent_authorization_revision IS DISTINCT FROM OLD.intent_authorization_revision
                       OR NEW.intent_created_on IS DISTINCT FROM OLD.intent_created_on
                       OR NEW.intent_expires_on IS DISTINCT FROM OLD.intent_expires_on
                       OR NEW.bound_pin_credential_revision IS DISTINCT FROM OLD.bound_pin_credential_revision THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document intent keeps what it was registered with' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.bound_content_sha256 IS NOT NULL AND NEW.bound_content_sha256 IS DISTINCT FROM OLD.bound_content_sha256 THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document intent is bound to its content once' USING ERRCODE = 'check_violation';
                    END IF;
                    -- BL-DOCSEC-01 DS-2a: the pending verifier of a Protected intent is never replaced; it is only purged, entirely, when the
                    -- intent closes (Consumed copies it into the registration; Abandoned discards it).
                    IF (NEW.pending_pin_protection_lineage_id IS DISTINCT FROM OLD.pending_pin_protection_lineage_id
                        OR NEW.pending_pin_secret_verifier IS DISTINCT FROM OLD.pending_pin_secret_verifier
                        OR NEW.pending_pin_hash_salt IS DISTINCT FROM OLD.pending_pin_hash_salt
                        OR NEW.pending_pin_hash_parameters_version IS DISTINCT FROM OLD.pending_pin_hash_parameters_version
                        OR NEW.pending_pin_protection_key_version IS DISTINCT FROM OLD.pending_pin_protection_key_version
                        OR NEW.pending_pin_protection_key_version_reference IS DISTINCT FROM OLD.pending_pin_protection_key_version_reference
                        OR NEW.pending_pin_credential_revision IS DISTINCT FROM OLD.pending_pin_credential_revision)
                       AND NOT (NEW.intent_state_name <> 'Open'
                                AND NEW.pending_pin_protection_lineage_id IS NULL AND NEW.pending_pin_secret_verifier IS NULL AND NEW.pending_pin_hash_salt IS NULL
                                AND NEW.pending_pin_hash_parameters_version IS NULL AND NEW.pending_pin_protection_key_version IS NULL
                                AND NEW.pending_pin_protection_key_version_reference IS NULL AND NEW.pending_pin_credential_revision IS NULL) THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a pending PIN verifier is only purged, when its intent closes' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                REVOKE ALL ON FUNCTION authority.guard_document_attachment_intent_transition() FROM PUBLIC;
                """);

            // BL-DOCSEC-01 DS-2a (§5.1, §5.6): a registration keeps its identity and origin; its revisions never go back; its protection lineage,
            // once set, is permanent (blocks and counters follow it); a level, state or salt change advances both the registration and the
            // credential revision; a Sealed registration never changes. A verifier re-computation (same salt and state) advances nothing.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_document_security_registration_write() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.document_security_registration_id IS DISTINCT FROM OLD.document_security_registration_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.form_record_id IS DISTINCT FROM OLD.form_record_id
                       OR NEW.file_attachment_id IS DISTINCT FROM OLD.file_attachment_id
                       OR NEW.registered_by_content_change_operation_id IS DISTINCT FROM OLD.registered_by_content_change_operation_id
                       OR NEW.registered_by_security_command_id IS DISTINCT FROM OLD.registered_by_security_command_id
                       OR NEW.registered_on_content_revision IS DISTINCT FROM OLD.registered_on_content_revision
                       OR NEW.registration_created_on IS DISTINCT FROM OLD.registration_created_on THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document security registration keeps its identity and origin' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.document_security_level = 'Sealed' THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a Sealed registration never changes' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.registration_revision < OLD.registration_revision OR NEW.pin_credential_revision < OLD.pin_credential_revision THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: registration and credential revisions never go back' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.pin_protection_lineage_id IS NOT NULL AND NEW.pin_protection_lineage_id IS DISTINCT FROM OLD.pin_protection_lineage_id THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a protection lineage is permanent' USING ERRCODE = 'check_violation';
                    END IF;
                    IF (NEW.document_security_level IS DISTINCT FROM OLD.document_security_level
                        OR NEW.pin_protection_state_name IS DISTINCT FROM OLD.pin_protection_state_name
                        OR NEW.pin_hash_salt IS DISTINCT FROM OLD.pin_hash_salt)
                       AND (NEW.registration_revision <= OLD.registration_revision OR NEW.pin_credential_revision <= OLD.pin_credential_revision) THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a protection change advances the registration and credential revisions' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_document_security_registration_write
                    BEFORE UPDATE ON authority.document_security_registrations
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_document_security_registration_write();
                REVOKE ALL ON FUNCTION authority.guard_document_security_registration_write() FROM PUBLIC;
                """);

            // BL-DOCSEC-01 DS-2a (§5.10): an unlock changes only once, from live to revoked (time and reason); everything it binds is immutable.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_document_access_unlock_write() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.unlock_revoked_on IS NOT NULL THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a revoked document unlock is final' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.document_access_unlock_id IS DISTINCT FROM OLD.document_access_unlock_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.form_record_id IS DISTINCT FROM OLD.form_record_id
                       OR NEW.file_attachment_id IS DISTINCT FROM OLD.file_attachment_id
                       OR NEW.authority_user_id IS DISTINCT FROM OLD.authority_user_id
                       OR NEW.authenticated_session_id IS DISTINCT FROM OLD.authenticated_session_id
                       OR NEW.unlock_authorization_revision IS DISTINCT FROM OLD.unlock_authorization_revision
                       OR NEW.unlock_pin_credential_revision IS DISTINCT FROM OLD.unlock_pin_credential_revision
                       OR NEW.unlock_registration_revision IS DISTINCT FROM OLD.unlock_registration_revision
                       OR NEW.unlock_record_challenge_policy_version IS DISTINCT FROM OLD.unlock_record_challenge_policy_version
                       OR NEW.unlock_created_on IS DISTINCT FROM OLD.unlock_created_on
                       OR NEW.unlock_expires_on IS DISTINCT FROM OLD.unlock_expires_on THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document unlock keeps what it was issued with' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_document_access_unlock_write
                    BEFORE UPDATE ON authority.document_access_unlocks
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_document_access_unlock_write();
                REVOKE ALL ON FUNCTION authority.guard_document_access_unlock_write() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_document_access_unlock_write ON authority.document_access_unlocks;
                DROP FUNCTION IF EXISTS authority.guard_document_access_unlock_write();
                DROP TRIGGER IF EXISTS trg_document_security_registration_write ON authority.document_security_registrations;
                DROP FUNCTION IF EXISTS authority.guard_document_security_registration_write();
                """);

            // The intent guard as it was before this migration (20261205184253).
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_document_attachment_intent_transition() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.intent_state_name <> 'Open' THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a % document intent is final', OLD.intent_state_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.document_attachment_intent_id IS DISTINCT FROM OLD.document_attachment_intent_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.form_record_id IS DISTINCT FROM OLD.form_record_id
                       OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id
                       OR NEW.field_definition_id IS DISTINCT FROM OLD.field_definition_id
                       OR NEW.file_attachment_id IS DISTINCT FROM OLD.file_attachment_id
                       OR NEW.intent_kind_name IS DISTINCT FROM OLD.intent_kind_name
                       OR NEW.upload_session_reference IS DISTINCT FROM OLD.upload_session_reference
                       OR NEW.intended_document_security_level IS DISTINCT FROM OLD.intended_document_security_level
                       OR NEW.intent_creator_user_id IS DISTINCT FROM OLD.intent_creator_user_id
                       OR NEW.declared_content_size_bytes IS DISTINCT FROM OLD.declared_content_size_bytes
                       OR NEW.intent_token_digest IS DISTINCT FROM OLD.intent_token_digest
                       OR NEW.replaced_attachment_version_number IS DISTINCT FROM OLD.replaced_attachment_version_number
                       OR NEW.restore_source_file_attachment_id IS DISTINCT FROM OLD.restore_source_file_attachment_id
                       OR NEW.restore_source_attachment_version_number IS DISTINCT FROM OLD.restore_source_attachment_version_number
                       OR NEW.import_authorization_id IS DISTINCT FROM OLD.import_authorization_id
                       OR NEW.import_manifest_digest IS DISTINCT FROM OLD.import_manifest_digest
                       OR NEW.import_attachment_ordinal IS DISTINCT FROM OLD.import_attachment_ordinal
                       OR NEW.import_binding_basis_name IS DISTINCT FROM OLD.import_binding_basis_name
                       OR NEW.intent_authorization_revision IS DISTINCT FROM OLD.intent_authorization_revision
                       OR NEW.intent_created_on IS DISTINCT FROM OLD.intent_created_on
                       OR NEW.intent_expires_on IS DISTINCT FROM OLD.intent_expires_on THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document intent keeps what it was registered with' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.bound_content_sha256 IS NOT NULL AND NEW.bound_content_sha256 IS DISTINCT FROM OLD.bound_content_sha256 THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document intent is bound to its content once' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                REVOKE ALL ON FUNCTION authority.guard_document_attachment_intent_transition() FROM PUBLIC;
                """);

            migrationBuilder.DropTable(
                name: "document_access_unlocks",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "document_pin_attempts",
                schema: "authority");

            migrationBuilder.DropIndex(
                name: "ix_document_security_registration_lineage",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_document_security_registration_origin",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_document_security_registration_pin",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_document_security_registration_revision",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropIndex(
                name: "ix_document_attachment_intent_record",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropCheckConstraint(
                name: "ck_document_attachment_intent_bound_pin_revision",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropCheckConstraint(
                name: "ck_document_attachment_intent_pending_pin",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropColumn(
                name: "key_proven_on",
                schema: "authority",
                table: "integrity_key_registrations");

            migrationBuilder.DropColumn(
                name: "provider_key_version_reference",
                schema: "authority",
                table: "integrity_key_registrations");

            migrationBuilder.DropColumn(
                name: "pin_credential_revision",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropColumn(
                name: "pin_hash_parameters_version",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropColumn(
                name: "pin_hash_salt",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropColumn(
                name: "pin_protection_key_version",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropColumn(
                name: "pin_protection_key_version_reference",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropColumn(
                name: "pin_protection_lineage_id",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropColumn(
                name: "pin_protection_state_name",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropColumn(
                name: "pin_secret_verifier",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropColumn(
                name: "registered_by_security_command_id",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropColumn(
                name: "registration_modified_on",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropColumn(
                name: "bound_pin_credential_revision",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropColumn(
                name: "pending_pin_credential_revision",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropColumn(
                name: "pending_pin_hash_parameters_version",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropColumn(
                name: "pending_pin_hash_salt",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropColumn(
                name: "pending_pin_protection_key_version",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropColumn(
                name: "pending_pin_protection_key_version_reference",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropColumn(
                name: "pending_pin_protection_lineage_id",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropColumn(
                name: "pending_pin_secret_verifier",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.AlterColumn<Guid>(
                name: "registered_by_content_change_operation_id",
                schema: "authority",
                table: "document_security_registrations",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_security_registration_revision",
                schema: "authority",
                table: "document_security_registrations",
                sql: "registration_revision >= 1 AND registered_on_content_revision >= 1");
        }
    }
}
