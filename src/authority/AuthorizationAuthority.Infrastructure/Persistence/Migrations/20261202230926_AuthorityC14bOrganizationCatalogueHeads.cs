using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC14bOrganizationCatalogueHeads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "initial_organization_defaults_json",
                schema: "authority",
                table: "organization_onboarding_requests",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "catalog_policy_fence_json",
                schema: "authority",
                table: "content_change_operations",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "organization_catalog_commands",
                schema: "authority",
                columns: table => new
                {
                    organization_catalog_command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_identity_binding_id = table.Column<Guid>(type: "uuid", nullable: true),
                    actor_authority_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    command_kind_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    command_idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    command_request_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    command_state_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    validated_head_revisions_json = table.Column<string>(type: "jsonb", nullable: false),
                    command_reason_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    reference_list_dependencies_json = table.Column<string>(type: "jsonb", nullable: true),
                    correlation_identifier = table.Column<Guid>(type: "uuid", nullable: false),
                    command_prepared_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    command_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    command_committed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    command_resolved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolution_reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_catalog_commands", x => x.organization_catalog_command_id);
                    table.CheckConstraint("ck_organization_catalog_command_actor", "((command_kind_name IN ('BOOTSTRAP','ONBOARDING','RECONCILIATION')) = (actor_identity_binding_id IS NULL)) AND ((actor_identity_binding_id IS NULL) = (command_idempotency_key IS NULL)) AND ((actor_identity_binding_id IS NULL) = (actor_authority_user_id IS NULL))");
                    table.CheckConstraint("ck_organization_catalog_command_digest", "octet_length(command_request_digest) = 32");
                    table.CheckConstraint("ck_organization_catalog_command_kind", "command_kind_name IN ('OPTION_POLICY_UPDATE','ORGANIZATION_SETTINGS_UPDATE','LIST_CONFIGURATION_UPDATE','LIST_DEPENDENCY_UPDATE','OPTION_AFFINITY_UPDATE','BOOTSTRAP','ONBOARDING','RECONCILIATION')");
                    table.CheckConstraint("ck_organization_catalog_command_resolution", "(command_state_name IN ('Prepared','Committed')) = (command_resolved_on IS NULL) AND (command_state_name IN ('Prepared','Abandoned')) = (command_committed_on IS NULL) AND command_expires_on > command_prepared_on");
                    table.CheckConstraint("ck_organization_catalog_command_state", "command_state_name IN ('Prepared','Committed','Finalized','Abandoned','RecoveryBlocked')");
                    table.ForeignKey(
                        name: "fk_organization_catalog_command_binding",
                        column: x => x.actor_identity_binding_id,
                        principalSchema: "authority",
                        principalTable: "identity_bindings",
                        principalColumn: "identity_binding_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_command_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "organization_catalog_head_revisions",
                schema: "authority",
                columns: table => new
                {
                    organization_catalog_head_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    catalog_type_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    head_revision = table.Column<long>(type: "bigint", nullable: false),
                    organization_catalog_command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    policy_body_json = table.Column<string>(type: "jsonb", nullable: false),
                    digest_scheme_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    revision_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_catalog_head_revisions", x => x.organization_catalog_head_revision_id);
                    table.CheckConstraint("ck_organization_catalog_head_revision_digest", "octet_length(policy_digest) = 32");
                    table.CheckConstraint("ck_organization_catalog_head_revision_key", "catalog_type_key IN ('REGION','COUNTRY','ADMINISTRATIVE_DIVISION','TIME_ZONE','LANGUAGE','DATE_FORMAT','NUMBER_FORMAT','LIST_OPTION','FIELD_OPTION','ORGANIZATION_DEFAULTS','LIST_DEPENDENCY','OPTION_AFFINITY')");
                    table.CheckConstraint("ck_organization_catalog_head_revision_number", "head_revision >= 1");
                    table.CheckConstraint("ck_organization_catalog_head_revision_scheme", "digest_scheme_name = 'organization-catalog/v1'");
                    table.ForeignKey(
                        name: "fk_organization_catalog_head_revision_command",
                        column: x => x.organization_catalog_command_id,
                        principalSchema: "authority",
                        principalTable: "organization_catalog_commands",
                        principalColumn: "organization_catalog_command_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_head_revision_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "organization_catalog_heads",
                schema: "authority",
                columns: table => new
                {
                    organization_catalog_head_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    catalog_type_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    head_revision = table.Column<long>(type: "bigint", nullable: false),
                    committed_policy_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    committed_catalog_command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_policy_digest = table.Column<byte[]>(type: "bytea", nullable: true),
                    head_provenance_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    baseline_provenance_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    head_state_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    pending_catalog_command_id = table.Column<Guid>(type: "uuid", nullable: true),
                    head_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    head_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_catalog_heads", x => x.organization_catalog_head_id);
                    table.CheckConstraint("ck_organization_catalog_head_committed", "(head_state_name = 'Committed') = (previous_policy_digest IS NOT NULL)");
                    table.CheckConstraint("ck_organization_catalog_head_digest", "octet_length(committed_policy_digest) = 32 AND (previous_policy_digest IS NULL OR octet_length(previous_policy_digest) = 32)");
                    table.CheckConstraint("ck_organization_catalog_head_key", "catalog_type_key IN ('REGION','COUNTRY','ADMINISTRATIVE_DIVISION','TIME_ZONE','LANGUAGE','DATE_FORMAT','NUMBER_FORMAT','LIST_OPTION','FIELD_OPTION','ORGANIZATION_DEFAULTS','LIST_DEPENDENCY','OPTION_AFFINITY')");
                    table.CheckConstraint("ck_organization_catalog_head_provenance", "head_provenance_name IN ('Command','Attested','TrustOnFirstUse') AND baseline_provenance_name IN ('Command','Attested','TrustOnFirstUse')");
                    table.CheckConstraint("ck_organization_catalog_head_revision", "head_revision >= 1");
                    table.CheckConstraint("ck_organization_catalog_head_state", "head_state_name IN ('Committed','Finalized','RecoveryBlocked')");
                    table.ForeignKey(
                        name: "fk_organization_catalog_head_committed_command",
                        column: x => x.committed_catalog_command_id,
                        principalSchema: "authority",
                        principalTable: "organization_catalog_commands",
                        principalColumn: "organization_catalog_command_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_head_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_organization_catalog_head_pending_command",
                        column: x => x.pending_catalog_command_id,
                        principalSchema: "authority",
                        principalTable: "organization_catalog_commands",
                        principalColumn: "organization_catalog_command_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_organization_catalog_command_state",
                schema: "authority",
                table: "organization_catalog_commands",
                columns: new[] { "organization_id", "command_state_name" });

            migrationBuilder.CreateIndex(
                name: "IX_organization_catalog_commands_actor_identity_binding_id",
                schema: "authority",
                table: "organization_catalog_commands",
                column: "actor_identity_binding_id");

            migrationBuilder.CreateIndex(
                name: "uq_organization_catalog_command_idempotency",
                schema: "authority",
                table: "organization_catalog_commands",
                columns: new[] { "organization_id", "command_idempotency_key" },
                unique: true,
                filter: "command_idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_organization_catalog_head_revision_number",
                schema: "authority",
                table: "organization_catalog_head_revisions",
                columns: new[] { "organization_id", "catalog_type_key", "head_revision" });

            migrationBuilder.CreateIndex(
                name: "uq_organization_catalog_head_revision_command_key",
                schema: "authority",
                table: "organization_catalog_head_revisions",
                columns: new[] { "organization_catalog_command_id", "catalog_type_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_organization_catalog_head_committed_command",
                schema: "authority",
                table: "organization_catalog_heads",
                column: "committed_catalog_command_id");

            migrationBuilder.CreateIndex(
                name: "ix_organization_catalog_head_pending_command",
                schema: "authority",
                table: "organization_catalog_heads",
                column: "pending_catalog_command_id");

            migrationBuilder.CreateIndex(
                name: "uq_organization_catalog_head_key",
                schema: "authority",
                table: "organization_catalog_heads",
                columns: new[] { "organization_id", "catalog_type_key" },
                unique: true);

            // Phase C14b (design §3.7; delta-review M7; re-review CM-1, X-1): the head protocol is enforced by the database too. A head is
            // never deleted; its identity is immutable; its revision only grows, by one, from Finalized to Committed to its pending command,
            // keeping the previous digest; a pending command is never superseded; a RecoveryBlocked head leaves that state only through the
            // dual-approved RECONCILIATION command (m13), re-registering its committed digest; a head body is immutable; a command moves only Prepared -> Committed | Abandoned and
            // Committed -> Finalized | RecoveryBlocked, and a terminal command is final. The content operation's catalogue fence is immutable.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_organization_catalog_head() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'C14b: an organization catalogue head is never deleted' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.organization_catalog_head_id IS DISTINCT FROM OLD.organization_catalog_head_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.catalog_type_key IS DISTINCT FROM OLD.catalog_type_key
                       OR NEW.head_created_on IS DISTINCT FROM OLD.head_created_on
                       OR NEW.baseline_provenance_name IS DISTINCT FROM OLD.baseline_provenance_name THEN
                        RAISE EXCEPTION 'C14b: the identity and baseline provenance of an organization catalogue head are immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.head_state_name = 'RecoveryBlocked' THEN
                        IF NEW.head_state_name = 'RecoveryBlocked' AND NEW.head_revision = OLD.head_revision
                           AND NEW.committed_policy_digest IS NOT DISTINCT FROM OLD.committed_policy_digest
                           AND NEW.committed_catalog_command_id IS NOT DISTINCT FROM OLD.committed_catalog_command_id
                           AND NEW.head_provenance_name IS NOT DISTINCT FROM OLD.head_provenance_name
                           AND NEW.pending_catalog_command_id IS NULL AND NEW.previous_policy_digest IS NULL THEN
                            RETURN NEW;
                        END IF;
                        -- m13: the only exit is the dual-approved reconciliation, re-registering the same committed digest as a new revision.
                        IF NEW.head_state_name = 'Committed' AND NEW.head_revision = OLD.head_revision + 1
                           AND NEW.committed_policy_digest = OLD.committed_policy_digest AND NEW.previous_policy_digest = OLD.committed_policy_digest
                           AND NEW.pending_catalog_command_id = NEW.committed_catalog_command_id
                           AND EXISTS (SELECT 1 FROM authority.organization_catalog_commands c
                                       WHERE c.organization_catalog_command_id = NEW.committed_catalog_command_id AND c.organization_id = NEW.organization_id
                                         AND c.command_kind_name = 'RECONCILIATION' AND c.command_state_name = 'Committed') THEN
                            RETURN NEW;
                        END IF;
                        RAISE EXCEPTION 'C14b: a RecoveryBlocked head changes only through the separately authorized reconciliation' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.head_revision < OLD.head_revision THEN
                        RAISE EXCEPTION 'C14b: an organization catalogue head revision never decreases' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.head_revision > OLD.head_revision AND (NEW.head_revision <> OLD.head_revision + 1
                       OR OLD.pending_catalog_command_id IS NULL
                       OR NEW.committed_catalog_command_id IS DISTINCT FROM OLD.pending_catalog_command_id
                       OR NEW.pending_catalog_command_id IS DISTINCT FROM OLD.pending_catalog_command_id
                       OR NEW.head_state_name <> 'Committed' OR OLD.head_state_name <> 'Finalized'
                       OR NEW.previous_policy_digest IS DISTINCT FROM OLD.committed_policy_digest) THEN
                        RAISE EXCEPTION 'C14b: a finalized head advances by one revision to its pending command, keeping the previous digest' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.head_revision = OLD.head_revision AND (NEW.committed_policy_digest IS DISTINCT FROM OLD.committed_policy_digest
                       OR NEW.committed_catalog_command_id IS DISTINCT FROM OLD.committed_catalog_command_id
                       OR NEW.head_provenance_name IS DISTINCT FROM OLD.head_provenance_name) THEN
                        RAISE EXCEPTION 'C14b: the committed state of a head changes only with its revision' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.pending_catalog_command_id IS NOT NULL AND NEW.pending_catalog_command_id IS NOT NULL
                       AND NEW.pending_catalog_command_id IS DISTINCT FROM OLD.pending_catalog_command_id THEN
                        RAISE EXCEPTION 'C14b: a pending catalogue command is never superseded' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.head_state_name = 'Committed' AND NEW.head_state_name = 'Committed' AND NEW.pending_catalog_command_id IS DISTINCT FROM OLD.pending_catalog_command_id THEN
                        RAISE EXCEPTION 'C14b: a committed command stays pending until it is finalized or blocked' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.head_state_name = 'Committed' AND NEW.head_state_name = 'Finalized' AND NEW.pending_catalog_command_id IS NOT NULL THEN
                        RAISE EXCEPTION 'C14b: a finalized head has no pending command' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_organization_catalog_head_guard
                    BEFORE UPDATE OR DELETE ON authority.organization_catalog_heads
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_organization_catalog_head();

                CREATE FUNCTION authority.guard_organization_catalog_head_revision() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    RAISE EXCEPTION 'C14b: a journalled catalogue head body is immutable' USING ERRCODE = 'check_violation';
                END
                $$;
                CREATE TRIGGER trg_organization_catalog_head_revision_guard
                    BEFORE UPDATE OR DELETE ON authority.organization_catalog_head_revisions
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_organization_catalog_head_revision();

                CREATE FUNCTION authority.guard_organization_catalog_command() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'C14b: an organization catalogue command is never deleted' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.command_state_name NOT IN ('Prepared', 'Committed') THEN
                        RAISE EXCEPTION 'C14b: a % organization catalogue command is final', OLD.command_state_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF NOT ((OLD.command_state_name = 'Prepared' AND NEW.command_state_name IN ('Prepared', 'Committed', 'Abandoned'))
                            OR (OLD.command_state_name = 'Committed' AND NEW.command_state_name IN ('Committed', 'Finalized', 'RecoveryBlocked'))) THEN
                        RAISE EXCEPTION 'C14b: organization catalogue command % cannot become %', OLD.command_state_name, NEW.command_state_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.organization_catalog_command_id IS DISTINCT FROM OLD.organization_catalog_command_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.actor_identity_binding_id IS DISTINCT FROM OLD.actor_identity_binding_id
                       OR NEW.actor_authority_user_id IS DISTINCT FROM OLD.actor_authority_user_id
                       OR NEW.command_kind_name IS DISTINCT FROM OLD.command_kind_name
                       OR NEW.command_idempotency_key IS DISTINCT FROM OLD.command_idempotency_key
                       OR NEW.command_request_digest IS DISTINCT FROM OLD.command_request_digest
                       OR NEW.validated_head_revisions_json IS DISTINCT FROM OLD.validated_head_revisions_json
                       OR NEW.command_reason_text IS DISTINCT FROM OLD.command_reason_text
                       OR NEW.reference_list_dependencies_json IS DISTINCT FROM OLD.reference_list_dependencies_json
                       OR NEW.command_prepared_on IS DISTINCT FROM OLD.command_prepared_on
                       OR NEW.command_expires_on IS DISTINCT FROM OLD.command_expires_on
                       OR (OLD.command_committed_on IS NOT NULL AND NEW.command_committed_on IS DISTINCT FROM OLD.command_committed_on) THEN
                        RAISE EXCEPTION 'C14b: a prepared organization catalogue command is immutable except for its state' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_organization_catalog_command_guard
                    BEFORE UPDATE OR DELETE ON authority.organization_catalog_commands
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_organization_catalog_command();

                CREATE FUNCTION authority.guard_content_operation_catalog_fence() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.catalog_policy_fence_json IS DISTINCT FROM OLD.catalog_policy_fence_json THEN
                        RAISE EXCEPTION 'C14b: the catalogue fence of a content operation is immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_content_operation_catalog_fence_guard
                    BEFORE UPDATE OF catalog_policy_fence_json ON authority.content_change_operations
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_content_operation_catalog_fence();

                REVOKE ALL ON FUNCTION authority.guard_organization_catalog_head() FROM PUBLIC;
                REVOKE ALL ON FUNCTION authority.guard_organization_catalog_head_revision() FROM PUBLIC;
                REVOKE ALL ON FUNCTION authority.guard_organization_catalog_command() FROM PUBLIC;
                REVOKE ALL ON FUNCTION authority.guard_content_operation_catalog_fence() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Development/Test only: a production rollback never runs Down (the heads are anti-rollback evidence).
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_content_operation_catalog_fence_guard ON authority.content_change_operations;
                DROP FUNCTION IF EXISTS authority.guard_content_operation_catalog_fence();
                DROP TRIGGER IF EXISTS trg_organization_catalog_head_guard ON authority.organization_catalog_heads;
                DROP TRIGGER IF EXISTS trg_organization_catalog_head_revision_guard ON authority.organization_catalog_head_revisions;
                DROP TRIGGER IF EXISTS trg_organization_catalog_command_guard ON authority.organization_catalog_commands;
                DROP FUNCTION IF EXISTS authority.guard_organization_catalog_head();
                DROP FUNCTION IF EXISTS authority.guard_organization_catalog_head_revision();
                DROP FUNCTION IF EXISTS authority.guard_organization_catalog_command();
                """);

            migrationBuilder.DropTable(
                name: "organization_catalog_head_revisions",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "organization_catalog_heads",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "organization_catalog_commands",
                schema: "authority");

            migrationBuilder.DropColumn(
                name: "initial_organization_defaults_json",
                schema: "authority",
                table: "organization_onboarding_requests");

            migrationBuilder.DropColumn(
                name: "catalog_policy_fence_json",
                schema: "authority",
                table: "content_change_operations");
        }
    }
}
