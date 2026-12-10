using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityBlDocSec01Ds2aJournalRevisionPositive : Migration
    {
        // OPERATOR NOTE: this constraint is validated against existing rows. A database that already holds a journal entry with
        // journal_stream_revision <= 0 (only a forged row can; the Authority never writes one) fails this migration. Do not delete or
        // edit the row: preserve it as evidence, run the journal verification sweeps, and escalate under the security incident process
        // before any repair. Check first: SELECT count(*) FROM authority.security_journal_entries WHERE journal_stream_revision <= 0;
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_journal_revision_positive",
                schema: "authority",
                table: "security_journal_entries",
                sql: "journal_stream_revision > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_journal_revision_positive",
                schema: "authority",
                table: "security_journal_entries");
        }
    }
}
