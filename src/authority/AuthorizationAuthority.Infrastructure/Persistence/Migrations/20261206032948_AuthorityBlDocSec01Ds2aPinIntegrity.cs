using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityBlDocSec01Ds2aPinIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "key_check_key_version",
                schema: "authority",
                table: "integrity_key_registrations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "key_check_mac",
                schema: "authority",
                table: "integrity_key_registrations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "protection_change_security_journal_entry_id",
                schema: "authority",
                table: "document_security_registrations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "attempt_pending_reservation_count",
                schema: "authority",
                table: "document_pin_attempts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "issued_by_security_journal_entry_id",
                schema: "authority",
                table: "document_access_unlocks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "unlock_record_gate_digest",
                schema: "authority",
                table: "document_access_unlocks",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_integrity_key_check",
                schema: "authority",
                table: "integrity_key_registrations",
                sql: "(key_check_mac IS NULL AND key_check_key_version IS NULL) OR (octet_length(key_check_mac) = 32 AND key_check_key_version >= 1)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_pin_attempt_pending",
                schema: "authority",
                table: "document_pin_attempts",
                sql: "attempt_pending_reservation_count >= 0");

            migrationBuilder.CreateIndex(
                name: "uq_document_access_unlock_journal_entry",
                schema: "authority",
                table: "document_access_unlocks",
                column: "issued_by_security_journal_entry_id",
                unique: true,
                filter: "issued_by_security_journal_entry_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_access_unlock_gate_digest",
                schema: "authority",
                table: "document_access_unlocks",
                sql: "unlock_record_gate_digest IS NULL OR octet_length(unlock_record_gate_digest) = 32");

            // DS-2a AI review M-2 (G08): a registration's protection change (level, state, lineage, salt, verifier, hash parameters, key version or
            // its reference, or the registration revision) must name the journal entry that authorized exactly that change: the owner command's
            // SecurityCommandCommitted entry (its normalized payload names the attachment, the new revisions, level, state, lineage and, for new
            // verifier material, all of it), a lazy re-computation's DocumentPinVerifierRecomputed entry (same protection, salt, parameters and
            // revisions; exactly the journalled new verifier and key version) or the purge scrub's DocumentPinProtectionPurged entry
            // (Secured/Removed tombstones of a purged record). Binding to the new, monotonic registration revision makes an earlier entry useless
            // for a later change. A deferred constraint trigger (checked at commit, whatever order the statements ran in); SECURITY INVOKER, fixed
            // search_path, PUBLIC execute revoked. A runtime credential can still append a forged journal entry (the journal has no insert
            // trigger, G8-4), but then the forgery is in the hash-chained journal, where journal verification (D-R) detects it; it can no longer
            // downgrade a document silently.
            migrationBuilder.Sql(ProtectionChangeSql);

            // DS-2a AI review M-2 (G08): a document unlock exists only with the DocumentUnlockIssued audit entry that names it (organization,
            // record, attachment, user, session, lineage, gate digest and every bound revision; a unique index lets one entry issue one unlock),
            // for a registration that is Active and Protected at exactly those revisions, and after the user's consecutive counter of that
            // lineage was settled as a success (count 0, no block). Same trigger discipline as above.
            migrationBuilder.Sql(UnlockIssuanceSql);

            // The unlock guard also keeps the two new columns (what an unlock was issued with never changes).
            migrationBuilder.Sql(UnlockGuardSql(withIssuance: true));
        }

        /// <summary>The deferred check of a registration's protection change (M-2).</summary>
        internal const string ProtectionChangeSql = """
            CREATE FUNCTION authority.require_document_protection_change_journal() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
            AS $$
            DECLARE
                entry_stream text;
                entry_kind text;
                entry_body jsonb;
                payload jsonb;
            BEGIN
                IF NEW.document_security_level IS NOT DISTINCT FROM OLD.document_security_level
                   AND NEW.pin_protection_state_name IS NOT DISTINCT FROM OLD.pin_protection_state_name
                   AND NEW.pin_hash_salt IS NOT DISTINCT FROM OLD.pin_hash_salt
                   AND NEW.pin_secret_verifier IS NOT DISTINCT FROM OLD.pin_secret_verifier
                   AND NEW.pin_hash_parameters_version IS NOT DISTINCT FROM OLD.pin_hash_parameters_version
                   AND NEW.pin_protection_key_version IS NOT DISTINCT FROM OLD.pin_protection_key_version
                   AND NEW.pin_protection_key_version_reference IS NOT DISTINCT FROM OLD.pin_protection_key_version_reference
                   AND NEW.pin_protection_lineage_id IS NOT DISTINCT FROM OLD.pin_protection_lineage_id
                   AND NEW.registration_revision IS NOT DISTINCT FROM OLD.registration_revision THEN
                    RETURN NULL;
                END IF;
                SELECT j.journal_stream_name, j.journal_event_kind, j.journal_event_body_json::jsonb -> 'body'
                  INTO entry_stream, entry_kind, entry_body
                  FROM authority.security_journal_entries j
                 WHERE j.security_journal_entry_id = NEW.protection_change_security_journal_entry_id
                   AND j.organization_id = NEW.organization_id;
                IF entry_body IS NULL THEN
                    RAISE EXCEPTION 'BL-DOCSEC-01: a protection change needs the journal entry that authorized it' USING ERRCODE = 'check_violation';
                END IF;
                IF entry_stream = 'authorization' AND entry_kind = 'SecurityCommandCommitted' THEN
                    payload := entry_body -> 'normalized_payload';
                    IF COALESCE(entry_body ->> 'command_kind', '') NOT IN ('ProtectDocument', 'ChangeDocumentPin', 'UnprotectDocument', 'ReadmitDocumentPinUser')
                       OR (payload ->> 'organization_id')::uuid IS DISTINCT FROM NEW.organization_id
                       OR (payload ->> 'form_record_id')::uuid IS DISTINCT FROM NEW.form_record_id
                       OR (payload ->> 'file_attachment_id')::uuid IS DISTINCT FROM NEW.file_attachment_id
                       OR (payload ->> 'registration_revision')::bigint IS DISTINCT FROM NEW.registration_revision
                       OR (payload ->> 'pin_credential_revision')::bigint IS DISTINCT FROM NEW.pin_credential_revision
                       OR (payload ->> 'document_security_level') IS DISTINCT FROM NEW.document_security_level
                       OR (payload ->> 'pin_protection_state_name') IS DISTINCT FROM NEW.pin_protection_state_name
                       OR (payload ->> 'pin_protection_lineage_id')::uuid IS DISTINCT FROM NEW.pin_protection_lineage_id
                       OR (NEW.pin_hash_salt IS NOT NULL
                           AND (NEW.pin_hash_salt IS DISTINCT FROM OLD.pin_hash_salt OR NEW.pin_secret_verifier IS DISTINCT FROM OLD.pin_secret_verifier
                                OR NEW.pin_hash_parameters_version IS DISTINCT FROM OLD.pin_hash_parameters_version
                                OR NEW.pin_protection_key_version IS DISTINCT FROM OLD.pin_protection_key_version
                                OR NEW.pin_protection_key_version_reference IS DISTINCT FROM OLD.pin_protection_key_version_reference)
                           AND (decode(payload -> 'pin_material' ->> 'pin_hash_salt', 'base64') IS DISTINCT FROM NEW.pin_hash_salt
                                OR decode(payload -> 'pin_material' ->> 'pin_secret_verifier', 'base64') IS DISTINCT FROM NEW.pin_secret_verifier
                                OR (payload -> 'pin_material' ->> 'pin_hash_parameters_version')::integer IS DISTINCT FROM NEW.pin_hash_parameters_version
                                OR (payload -> 'pin_material' ->> 'pin_protection_key_version')::integer IS DISTINCT FROM NEW.pin_protection_key_version
                                OR (payload -> 'pin_material' ->> 'pin_protection_key_version_reference') IS DISTINCT FROM NEW.pin_protection_key_version_reference)) THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: the journal entry does not authorize this protection change' USING ERRCODE = 'check_violation';
                    END IF;
                ELSIF entry_stream = 'audit' AND entry_kind = 'DocumentPinVerifierRecomputed' THEN
                    -- A lazy re-computation: the same protection at the same revisions, with exactly the journalled new verifier.
                    payload := entry_body -> 'pin_material';
                    IF NEW.document_security_level IS DISTINCT FROM OLD.document_security_level
                       OR NEW.pin_protection_state_name IS DISTINCT FROM OLD.pin_protection_state_name
                       OR NEW.pin_protection_lineage_id IS DISTINCT FROM OLD.pin_protection_lineage_id
                       OR NEW.pin_hash_salt IS DISTINCT FROM OLD.pin_hash_salt
                       OR NEW.pin_hash_parameters_version IS DISTINCT FROM OLD.pin_hash_parameters_version
                       OR NEW.registration_revision IS DISTINCT FROM OLD.registration_revision
                       OR NEW.pin_credential_revision IS DISTINCT FROM OLD.pin_credential_revision
                       OR (entry_body ->> 'file_attachment_id')::uuid IS DISTINCT FROM NEW.file_attachment_id
                       OR (entry_body ->> 'registration_revision')::bigint IS DISTINCT FROM NEW.registration_revision
                       OR (entry_body ->> 'pin_credential_revision')::bigint IS DISTINCT FROM NEW.pin_credential_revision
                       OR decode(payload ->> 'pin_secret_verifier', 'base64') IS DISTINCT FROM NEW.pin_secret_verifier
                       OR (payload ->> 'pin_protection_key_version')::integer IS DISTINCT FROM NEW.pin_protection_key_version
                       OR (payload ->> 'pin_protection_key_version_reference') IS DISTINCT FROM NEW.pin_protection_key_version_reference THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: the journal entry does not authorize this protection change' USING ERRCODE = 'check_violation';
                    END IF;
                ELSIF entry_stream = 'audit' AND entry_kind = 'DocumentPinProtectionPurged' THEN
                    IF NEW.document_security_level IS DISTINCT FROM 'Secured' OR NEW.pin_protection_state_name IS DISTINCT FROM 'Removed'
                       OR (entry_body ->> 'form_record_id')::uuid IS DISTINCT FROM NEW.form_record_id
                       OR NOT EXISTS (SELECT 1 FROM authority.record_content_heads h
                                       WHERE h.organization_id = NEW.organization_id AND h.form_record_id = NEW.form_record_id AND h.content_head_purged_on IS NOT NULL)
                       OR NOT EXISTS (SELECT 1 FROM jsonb_array_elements(COALESCE(entry_body -> 'removed_protections', '[]'::jsonb)) p
                                       WHERE (p ->> 'file_attachment_id')::uuid = NEW.file_attachment_id
                                         AND (p ->> 'registration_revision')::bigint = NEW.registration_revision
                                         AND (p ->> 'pin_credential_revision')::bigint = NEW.pin_credential_revision
                                         AND (p ->> 'pin_protection_lineage_id')::uuid IS NOT DISTINCT FROM NEW.pin_protection_lineage_id) THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: the journal entry does not authorize this protection change' USING ERRCODE = 'check_violation';
                    END IF;
                ELSE
                    RAISE EXCEPTION 'BL-DOCSEC-01: the journal entry does not authorize this protection change' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NULL;
            END
            $$;
            REVOKE ALL ON FUNCTION authority.require_document_protection_change_journal() FROM PUBLIC;
            CREATE CONSTRAINT TRIGGER trg_document_protection_change_journal
                AFTER UPDATE ON authority.document_security_registrations
                DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION authority.require_document_protection_change_journal();
            """;

        /// <summary>The deferred check of a document unlock's issuance (M-2).</summary>
        internal const string UnlockIssuanceSql = """
            CREATE FUNCTION authority.require_document_unlock_issuance() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
            AS $$
            DECLARE
                entry_body jsonb;
                lineage uuid;
            BEGIN
                SELECT j.journal_event_body_json::jsonb -> 'body' INTO entry_body
                  FROM authority.security_journal_entries j
                 WHERE j.security_journal_entry_id = NEW.issued_by_security_journal_entry_id
                   AND j.organization_id = NEW.organization_id
                   AND j.journal_stream_name = 'audit'
                   AND j.journal_event_kind = 'DocumentUnlockIssued';
                IF entry_body IS NULL
                   OR (entry_body ->> 'document_access_unlock_id')::uuid IS DISTINCT FROM NEW.document_access_unlock_id
                   OR (entry_body ->> 'form_record_id')::uuid IS DISTINCT FROM NEW.form_record_id
                   OR (entry_body ->> 'file_attachment_id')::uuid IS DISTINCT FROM NEW.file_attachment_id
                   OR (entry_body ->> 'authority_user_id')::uuid IS DISTINCT FROM NEW.authority_user_id
                   OR (entry_body ->> 'authenticated_session_id')::uuid IS DISTINCT FROM NEW.authenticated_session_id
                   OR (entry_body ->> 'authorization_revision')::bigint IS DISTINCT FROM NEW.unlock_authorization_revision
                   OR (entry_body ->> 'unlock_pin_credential_revision')::bigint IS DISTINCT FROM NEW.unlock_pin_credential_revision
                   OR (entry_body ->> 'unlock_registration_revision')::bigint IS DISTINCT FROM NEW.unlock_registration_revision
                   OR (entry_body ->> 'unlock_record_challenge_policy_version')::bigint IS DISTINCT FROM NEW.unlock_record_challenge_policy_version
                   OR NEW.unlock_record_gate_digest IS NULL
                   OR (entry_body ->> 'unlock_record_gate_digest') IS DISTINCT FROM encode(NEW.unlock_record_gate_digest, 'hex') THEN
                    RAISE EXCEPTION 'BL-DOCSEC-01: a document unlock needs the journal entry that issued it' USING ERRCODE = 'check_violation';
                END IF;
                lineage := (entry_body ->> 'pin_protection_lineage_id')::uuid;
                IF NOT EXISTS (SELECT 1 FROM authority.document_security_registrations r
                                WHERE r.organization_id = NEW.organization_id AND r.file_attachment_id = NEW.file_attachment_id AND r.form_record_id = NEW.form_record_id
                                  AND r.document_security_level = 'Protected' AND r.pin_protection_state_name = 'Active'
                                  AND r.pin_protection_lineage_id = lineage
                                  AND r.pin_credential_revision = NEW.unlock_pin_credential_revision AND r.registration_revision = NEW.unlock_registration_revision) THEN
                    RAISE EXCEPTION 'BL-DOCSEC-01: a document unlock binds the current Active protection' USING ERRCODE = 'check_violation';
                END IF;
                IF NOT EXISTS (SELECT 1 FROM authority.document_pin_attempts a
                                WHERE a.organization_id = NEW.organization_id AND a.attempt_scope_name = 'UserDocumentConsecutive'
                                  AND a.authority_user_id = NEW.authority_user_id AND a.pin_protection_lineage_id = lineage
                                  AND a.attempt_failure_count = 0 AND a.user_document_blocked_on IS NULL) THEN
                    RAISE EXCEPTION 'BL-DOCSEC-01: a document unlock follows a settled successful PIN attempt' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NULL;
            END
            $$;
            REVOKE ALL ON FUNCTION authority.require_document_unlock_issuance() FROM PUBLIC;
            CREATE CONSTRAINT TRIGGER trg_document_unlock_issuance
                AFTER INSERT ON authority.document_access_unlocks
                DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION authority.require_document_unlock_issuance();
            """;

        /// <summary>The unlock guard (BEFORE UPDATE): only live to revoked; everything bound is immutable (with the M-2 and m-1 columns when <paramref name="withIssuance"/>).</summary>
        internal static string UnlockGuardSql(bool withIssuance) => """
            CREATE OR REPLACE FUNCTION authority.guard_document_access_unlock_write() RETURNS trigger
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
                   OR NEW.unlock_expires_on IS DISTINCT FROM OLD.unlock_expires_on
            """ + (withIssuance ? """
                   OR NEW.unlock_record_gate_digest IS DISTINCT FROM OLD.unlock_record_gate_digest
                   OR NEW.issued_by_security_journal_entry_id IS DISTINCT FROM OLD.issued_by_security_journal_entry_id
            """ : string.Empty) + """
                THEN
                    RAISE EXCEPTION 'BL-DOCSEC-01: a document unlock keeps what it was issued with' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $$;
            REVOKE ALL ON FUNCTION authority.guard_document_access_unlock_write() FROM PUBLIC;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_document_unlock_issuance ON authority.document_access_unlocks;
                DROP FUNCTION IF EXISTS authority.require_document_unlock_issuance();
                DROP TRIGGER IF EXISTS trg_document_protection_change_journal ON authority.document_security_registrations;
                DROP FUNCTION IF EXISTS authority.require_document_protection_change_journal();
                """);
            migrationBuilder.Sql(UnlockGuardSql(withIssuance: false));

            migrationBuilder.DropCheckConstraint(
                name: "ck_integrity_key_check",
                schema: "authority",
                table: "integrity_key_registrations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_document_pin_attempt_pending",
                schema: "authority",
                table: "document_pin_attempts");

            migrationBuilder.DropIndex(
                name: "uq_document_access_unlock_journal_entry",
                schema: "authority",
                table: "document_access_unlocks");

            migrationBuilder.DropCheckConstraint(
                name: "ck_document_access_unlock_gate_digest",
                schema: "authority",
                table: "document_access_unlocks");

            migrationBuilder.DropColumn(
                name: "key_check_key_version",
                schema: "authority",
                table: "integrity_key_registrations");

            migrationBuilder.DropColumn(
                name: "key_check_mac",
                schema: "authority",
                table: "integrity_key_registrations");

            migrationBuilder.DropColumn(
                name: "protection_change_security_journal_entry_id",
                schema: "authority",
                table: "document_security_registrations");

            migrationBuilder.DropColumn(
                name: "attempt_pending_reservation_count",
                schema: "authority",
                table: "document_pin_attempts");

            migrationBuilder.DropColumn(
                name: "issued_by_security_journal_entry_id",
                schema: "authority",
                table: "document_access_unlocks");

            migrationBuilder.DropColumn(
                name: "unlock_record_gate_digest",
                schema: "authority",
                table: "document_access_unlocks");
        }
    }
}
