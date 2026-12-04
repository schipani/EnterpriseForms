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
        statements.AddRange(RetentionPurgeDeletableTables.Select(t => $"GRANT SELECT, DELETE ON public.{t} TO {purgeRole}"));
        foreach (var statement in statements)
        {
#pragma warning disable EF1002 // identifiers validated above; never request input
            context.Database.ExecuteSqlRaw(statement);
#pragma warning restore EF1002
        }

        return true;
    }
}
