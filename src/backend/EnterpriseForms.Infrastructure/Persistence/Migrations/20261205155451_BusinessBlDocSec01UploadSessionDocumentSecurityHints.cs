using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessBlDocSec01UploadSessionDocumentSecurityHints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "authority_allocated_attachment_id",
                table: "upload_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "authority_document_intent_id",
                table: "upload_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "requested_document_security_level",
                table: "upload_sessions",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_upload_sessions_document_security_level",
                table: "upload_sessions",
                sql: "requested_document_security_level IS NULL OR requested_document_security_level IN ('Secured','Protected','Sealed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_upload_sessions_document_security_level",
                table: "upload_sessions");

            migrationBuilder.DropColumn(
                name: "authority_allocated_attachment_id",
                table: "upload_sessions");

            migrationBuilder.DropColumn(
                name: "authority_document_intent_id",
                table: "upload_sessions");

            migrationBuilder.DropColumn(
                name: "requested_document_security_level",
                table: "upload_sessions");
        }
    }
}
