using Microsoft.EntityFrameworkCore;

namespace EnterpriseForms.Infrastructure.Features.Organizations.Retention;

/// <summary>
/// Phase C16 (OD-AI-9, G08): grants of the separate retention purge role. Kept apart from <c>BusinessRuntimeGrants</c>: the runtime role
/// never receives DELETE; this role (its own credential, created by the cluster bootstrap) is used only by the worker's purge connection.
/// </summary>
public static class RetentionPurgeGrants
{
    /// <summary>
    /// Phase C16 (OD-AI-9, G08): the tables the separate retention purge role may delete from (with SELECT for the predicates). The runtime role
    /// never gets DELETE; only the worker's purge connection uses this role, and only inside a disposition that also records its item.
    /// </summary>
    public static readonly string[] RetentionPurgeDeletableTables =
    [
        "field_string_values", "field_integer_values", "field_decimal_values", "field_date_values", "field_date_time_values", "field_guid_values", "field_boolean_values",
        "field_option_values", "field_encrypted_values", "form_record_group_revisions", "file_attachment_versions", "file_attachments", "document_processing_jobs", "upload_sessions",
        "form_record_revisions", "import_duplicate_keys", "import_job_rows", "import_job_parts", "import_jobs", "export_job_records", "export_job_parts", "export_jobs", "record_access_requests",
    ];

    /// <summary>
    /// C17-M4: the tables organization offboarding additionally deletes from (offboarding-only classes, organization scope, only under an
    /// offboarding case's authorization). Kept as a separate list so the retention-policy deletions stay reviewable on their own.
    /// </summary>
    public static readonly string[] OffboardingDeletableTables =
    [
        "imported_record_revisions", "migration_import_job_parts", "migration_import_jobs", "record_share_fields", "record_shares", "form_record_relationships",
        "form_record_creation_attempts", "field_protection_migration_items", "field_protection_reconciliations", "field_protection_migrations", "form_records",
        "organization_catalog_option_policies", "field_options", "field_definitions", "group_definitions", "form_relationship_definitions", "form_definition_translations",
        "legal_holds", "form_drafts", "form_versions", "form_definitions", "organization_setting_candidates", "organization_settings", "organization_brandings",
        "organization_security_policies", "organization_list_configurations", "list_option_dependencies", "option_geographic_affinities", "option_list_items", "option_lists",
        "organization_catalog_changes", "field_concepts", "user_preferences", "user_ui_preferences", "user_presences", "user_notifications", "team_memberships",
        "team_membership_projection_states", "teams", "retention_policies", "import_duplicate_mac_keys", "record_registration_abandonment_checks", "authority_command_operations",
    ];

    /// <summary>C17-M4: the personal columns of <c>users</c> offboarding erases (ids, issuer and subject are never updated).</summary>
    public const string UserErasableColumns = "display_name, email_address, identity_display_name, preferred_name, job_title, is_active, is_display_name_overridden, last_signed_in_on";

    /// <summary>
    /// Grants the retention purge role (created by the cluster bootstrap with its own credential; never by a migration). Returns false, granting
    /// nothing, when the role does not exist (a cluster initialized before Phase C16): purges then fail closed until an administrator creates it.
    /// </summary>
    public static bool Apply(DbContext context, string purgeRole)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!System.Text.RegularExpressions.Regex.IsMatch(purgeRole, "^[a-z_][a-z0-9_]{0,62}$"))
        {
            throw new ArgumentException("purge role must be a plain lowercase identifier", nameof(purgeRole));
        }

        if (!context.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM pg_roles WHERE rolname = {purgeRole}").Any())
        {
            return false;
        }

        var statements = new List<string>
        {
            $"GRANT USAGE ON SCHEMA public TO {purgeRole}",
            $"REVOKE ALL ON ALL TABLES IN SCHEMA public FROM {purgeRole}",
            $"GRANT SELECT, INSERT ON public.retention_disposition_items TO {purgeRole}",
            $"GRANT SELECT, UPDATE (record_status) ON public.form_records TO {purgeRole}",
        };
        statements.AddRange(RetentionPurgeDeletableTables.Concat(OffboardingDeletableTables).Distinct(StringComparer.Ordinal).Select(t => $"GRANT SELECT, DELETE ON public.{t} TO {purgeRole}"));
        statements.Add($"GRANT SELECT, UPDATE ({UserErasableColumns}) ON public.users TO {purgeRole}"); // C17-M4
        statements.Add($"GRANT SELECT, UPDATE (tenant_lifecycle_status) ON public.tenants TO {purgeRole}"); // C17 re-review R-5
        foreach (var statement in statements)
        {
#pragma warning disable EF1002 // identifiers validated above; never request input
            context.Database.ExecuteSqlRaw(statement);
#pragma warning restore EF1002
        }

        return true;
    }
}
