using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC15RecordAccessChallenges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "record_access_challenges",
                schema: "authority",
                columns: table => new
                {
                    record_access_challenge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    challenge_type_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    challenge_secret_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    challenge_hash_salt = table.Column<byte[]>(type: "bytea", nullable: false),
                    challenge_hash_parameters_version = table.Column<int>(type: "integer", nullable: false),
                    challenge_policy_version = table.Column<long>(type: "bigint", nullable: false),
                    is_challenge_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    unlock_lifetime_minutes = table.Column<int>(type: "integer", nullable: false),
                    challenge_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    challenge_created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    challenge_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    challenge_modified_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    challenge_revoked_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_configure_idempotency_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    last_configure_request_digest = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_record_access_challenges", x => x.record_access_challenge_id);
                    table.CheckConstraint("ck_record_access_challenge_idempotency", "(last_configure_idempotency_key IS NULL) = (last_configure_request_digest IS NULL) AND (last_configure_request_digest IS NULL OR octet_length(last_configure_request_digest) = 32)");
                    table.CheckConstraint("ck_record_access_challenge_policy", "challenge_policy_version >= 1 AND unlock_lifetime_minutes BETWEEN 1 AND 60");
                    table.CheckConstraint("ck_record_access_challenge_secret", "(is_challenge_enabled AND octet_length(challenge_secret_hash) = 32 AND octet_length(challenge_hash_salt) = 16 AND challenge_hash_parameters_version >= 1 AND challenge_revoked_on IS NULL) OR (NOT is_challenge_enabled AND octet_length(challenge_secret_hash) = 0 AND octet_length(challenge_hash_salt) = 0 AND challenge_revoked_on IS NOT NULL)");
                    table.CheckConstraint("ck_record_access_challenge_type", "challenge_type_name = 'Passphrase'");
                    table.ForeignKey(
                        name: "fk_record_access_challenge_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "record_access_unlocks",
                schema: "authority",
                columns: table => new
                {
                    record_access_unlock_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    authority_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    authenticated_session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    challenge_policy_version = table.Column<long>(type: "bigint", nullable: false),
                    unlock_authorization_revision = table.Column<long>(type: "bigint", nullable: false),
                    unlock_issued_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    unlock_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    unlock_revoked_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    unlock_revocation_reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_record_access_unlocks", x => x.record_access_unlock_id);
                    table.CheckConstraint("ck_record_access_unlock_lifetime", "unlock_expires_on > unlock_issued_on AND unlock_expires_on <= unlock_issued_on + interval '60 minutes'");
                    table.CheckConstraint("ck_record_access_unlock_revocation", "(unlock_revoked_on IS NULL) = (unlock_revocation_reason IS NULL)");
                    table.CheckConstraint("ck_record_access_unlock_versions", "challenge_policy_version >= 1 AND unlock_authorization_revision >= 0");
                    table.ForeignKey(
                        name: "fk_record_access_unlock_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_record_access_unlock_session",
                        column: x => x.authenticated_session_id,
                        principalSchema: "authority",
                        principalTable: "authenticated_sessions",
                        principalColumn: "authenticated_session_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "record_challenge_attempts",
                schema: "authority",
                columns: table => new
                {
                    record_challenge_attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_scope_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    authority_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    failed_attempt_count = table.Column<int>(type: "integer", nullable: false),
                    attempt_window_started_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    locked_out_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_attempt_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_record_challenge_attempts", x => x.record_challenge_attempt_id);
                    table.CheckConstraint("ck_record_challenge_attempt_count", "failed_attempt_count >= 0");
                    table.CheckConstraint("ck_record_challenge_attempt_scope", "(attempt_scope_name = 'UserRecord' AND authority_user_id IS NOT NULL) OR (attempt_scope_name = 'Record' AND authority_user_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_record_challenge_attempt_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "uq_record_access_challenge_record",
                schema: "authority",
                table: "record_access_challenges",
                columns: new[] { "organization_id", "form_record_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_record_access_unlock_holder",
                schema: "authority",
                table: "record_access_unlocks",
                columns: new[] { "organization_id", "form_record_id", "authority_user_id", "authenticated_session_id" });

            migrationBuilder.CreateIndex(
                name: "ix_record_access_unlock_session",
                schema: "authority",
                table: "record_access_unlocks",
                column: "authenticated_session_id");

            migrationBuilder.CreateIndex(
                name: "uq_record_challenge_attempt_scope",
                schema: "authority",
                table: "record_challenge_attempts",
                columns: new[] { "organization_id", "form_record_id", "attempt_scope_name", "authority_user_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "record_access_challenges",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "record_access_unlocks",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "record_challenge_attempts",
                schema: "authority");
        }
    }
}
