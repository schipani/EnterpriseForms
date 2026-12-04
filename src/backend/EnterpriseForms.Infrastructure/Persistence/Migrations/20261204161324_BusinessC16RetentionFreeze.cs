using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Phase C16 (C16-AIR-01): freezes decided retention proposals and runs in the business database. The Authority holds and checks the
    /// approved scope; these guards keep the business display rows consistent with it (scope, cut-offs and basis never change, a decided
    /// proposal and a finished run are final).
    /// </summary>
    public partial class BusinessC16RetentionFreeze : Migration
    {
        private const string UpSql = """
            CREATE OR REPLACE FUNCTION public.retention_purge_proposals_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.retention_purge_proposal_id IS DISTINCT FROM OLD.retention_purge_proposal_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.disposition_basis_name IS DISTINCT FROM OLD.disposition_basis_name OR NEW.proposal_scope_name IS DISTINCT FROM OLD.proposal_scope_name
                   OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id OR NEW.proposal_cutoffs_json IS DISTINCT FROM OLD.proposal_cutoffs_json
                   OR NEW.proposal_scope_digest_hex IS DISTINCT FROM OLD.proposal_scope_digest_hex OR NEW.proposal_reason_text IS DISTINCT FROM OLD.proposal_reason_text
                   OR NEW.estimated_item_count IS DISTINCT FROM OLD.estimated_item_count OR NEW.proposed_by_user_id IS DISTINCT FROM OLD.proposed_by_user_id
                   OR NEW.proposed_on IS DISTINCT FROM OLD.proposed_on OR NEW.proposal_expires_on IS DISTINCT FROM OLD.proposal_expires_on THEN
                    RAISE EXCEPTION 'RETENTION_PROPOSAL_SCOPE_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.proposal_status_name <> 'Proposed' THEN
                    RAISE EXCEPTION 'RETENTION_PROPOSAL_DECIDED' USING ERRCODE = 'check_violation';
                END IF;
                IF NEW.proposal_status_name NOT IN ('Proposed','Approved','Rejected','Withdrawn','Expired') OR NEW.proposal_revision <= OLD.proposal_revision THEN
                    RAISE EXCEPTION 'RETENTION_PROPOSAL_TRANSITION_REFUSED' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;

            CREATE OR REPLACE FUNCTION public.retention_purge_runs_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.retention_purge_run_id IS DISTINCT FROM OLD.retention_purge_run_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.disposition_operation_id IS DISTINCT FROM OLD.disposition_operation_id OR NEW.retention_purge_proposal_id IS DISTINCT FROM OLD.retention_purge_proposal_id
                   OR NEW.disposition_basis_name IS DISTINCT FROM OLD.disposition_basis_name OR NEW.run_scope_name IS DISTINCT FROM OLD.run_scope_name
                   OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id OR NEW.form_record_id IS DISTINCT FROM OLD.form_record_id
                   OR NEW.run_category_names_json IS DISTINCT FROM OLD.run_category_names_json OR NEW.run_queued_on IS DISTINCT FROM OLD.run_queued_on
                   OR NEW.requested_by_user_id IS DISTINCT FROM OLD.requested_by_user_id THEN
                    RAISE EXCEPTION 'RETENTION_RUN_SCOPE_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.run_status_name IN ('Completed','Failed') THEN
                    RAISE EXCEPTION 'RETENTION_RUN_FINISHED' USING ERRCODE = 'check_violation';
                END IF;
                IF NEW.run_status_name <> OLD.run_status_name AND (OLD.run_status_name, NEW.run_status_name) NOT IN (
                    ('Queued','Running'), ('Queued','Failed'), ('Running','Completed'), ('Running','Failed')) THEN
                    RAISE EXCEPTION 'RETENTION_RUN_TRANSITION_REFUSED' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END
            $guard$;

            REVOKE ALL ON FUNCTION public.retention_purge_proposals_guard() FROM PUBLIC;
            REVOKE ALL ON FUNCTION public.retention_purge_runs_guard() FROM PUBLIC;

            CREATE TRIGGER trg_retention_purge_proposals_guard BEFORE UPDATE ON public.retention_purge_proposals
                FOR EACH ROW EXECUTE FUNCTION public.retention_purge_proposals_guard();
            CREATE TRIGGER trg_retention_purge_runs_guard BEFORE UPDATE ON public.retention_purge_runs
                FOR EACH ROW EXECUTE FUNCTION public.retention_purge_runs_guard();
            """;

        private const string DownSql = """
            DROP TRIGGER IF EXISTS trg_retention_purge_runs_guard ON public.retention_purge_runs;
            DROP TRIGGER IF EXISTS trg_retention_purge_proposals_guard ON public.retention_purge_proposals;
            DROP FUNCTION IF EXISTS public.retention_purge_runs_guard();
            DROP FUNCTION IF EXISTS public.retention_purge_proposals_guard();
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(UpSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DownSql);
        }
    }
}
