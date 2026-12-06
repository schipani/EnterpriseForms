using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EnterpriseForms.Infrastructure.Persistence;

/// <summary>
/// Least-privilege grants for the business API runtime role (business-postgres-privileges.reference.sql, G08).
/// Signed staged content and audit events are insert-only for the runtime; projection tables allow update; nothing
/// allows DELETE or DDL. A compromised runtime credential therefore cannot erase staged revisions or audit rows; a DBA
/// still can (and is detected by the authority head/manifest, never prevented — PRIVILEGED_POSTGRESQL_ACCESS.md §1).
/// </summary>
public static class BusinessRuntimeGrants
{
    private static readonly string[] InsertOnlyTables =
    [
        "form_record_revisions", "field_string_values", "field_integer_values", "field_decimal_values", "field_date_values", "field_date_time_values", "field_guid_values", "field_boolean_values", "field_option_values", "field_encrypted_values",
        "form_versions", "field_definitions", "audit_events", "file_attachment_versions", "group_definitions", "form_record_group_revisions",
        "form_record_creation_attempts",
        // Phase C8 (C8-M1-01/02): durable team-membership operations and the per-pair roster watermark. Insert plus the
        // column-level UPDATE below only: identity columns are never updatable by the runtime role, and nothing is deletable.
        "authority_command_operations", "team_membership_projection_states",
        // Security monitoring (PG-056): incident triage. Occurrence history and notes are insert-only; an incident allows only the
        // column-level UPDATE below (identity, key and first detection are never updatable; a schema-owned trigger keeps counts monotonic).
        "security_incidents", "security_incident_occurrences", "security_incident_notes",
        // C11 (WP-0 Sections 3.1, 3.2): access requests and notifications. Insert plus the column-level UPDATE below; identity, requester,
        // target and kind columns are never updatable by the runtime role, and nothing is deletable.
        "record_access_requests", "user_notifications",
        // Phase C12 (WP-0 §5): export jobs, their Authority-resolved record hints and part attempts. Insert plus the column-level UPDATE
        // below only (no DELETE: rows are deleted only by the C16 retention purge); schema-owned triggers keep identity immutable, the
        // state machine forward-only and committed parts unchanged except by purge (wrapped key erased).
        "export_jobs", "export_job_records", "export_job_parts",
        // Phase C13 (WP-0 §3.12, §5): import jobs, their part attempts and dry-run rows. Insert plus the column-level UPDATE below only
        // (no DELETE; identity columns are never updatable). The duplicate ledger and its sealed MAC key versions are insert-only (no UPDATE
        // grant at all). Schema-owned triggers keep the state machine forward-only, the bound digests frozen once approved, committed parts
        // unchanged except by purge and committed row outcomes final.
        "import_jobs", "import_job_parts", "import_job_rows", "import_duplicate_keys", "import_duplicate_mac_keys",
        // Phase C16 (OD-AI-10): the Worker's abandonment nomination bookkeeping (an untrusted hint). Insert plus the column-level UPDATE of the
        // answer columns below; no DELETE.
        "record_registration_abandonment_checks",
        // Phase C14 (WP-0 §3.5): form-name translations. Insert plus the column-level UPDATE below only (no DELETE: removal is soft);
        // identity, tenant, form, language and creation columns are never updatable, and a schema-owned trigger keeps a removed row final.
        "form_definition_translations",
        // Phase C14b (WP-0 §3.2, §3.3, §3.7, §5; delta review M5, M7, m12): Authority-headed organization catalogue row versions, the
        // business change records and organization-defaults candidates. Insert plus the column-level UPDATE of the state columns below only
        // (identity and payload are never updatable; schema-owned guards keep transitions forward-only and global seeded rows immutable).
        // No DELETE: an abandoned candidate is tombstoned by its state column.
        "organization_catalog_option_policies", "organization_list_configurations", "list_option_dependencies", "option_geographic_affinities",
        "organization_catalog_changes", "organization_setting_candidates",
        // Phase C16 (OD-AI-9): purge decisions and the per-item disposition report are insert-only evidence for the runtime role (the purge
        // role inserts items too); nothing is deletable by the runtime.
        "retention_purge_approvals", "retention_disposition_items",
        // Phase C17 (OD-AI-15/16): migration import jobs and their staged package parts (insert plus the column-level UPDATE below; identity
        // columns are never updatable, nothing is deletable) and the insert-only imported-revision provenance markers.
        "migration_import_jobs", "migration_import_job_parts", "imported_record_revisions",
    ];

    /// <summary>
    /// Phase C14b (WP-0 §3.1, §5): the global reference catalogues are read-only for the runtime role (SELECT only). They change only by
    /// migration; the loaded rows are verified against the build-compiled reference-catalog/v1 digests, so a write by anyone else is detected.
    /// </summary>
    private static readonly string[] ReadOnlyTables =
    [
        "geographic_regions", "countries", "administrative_divisions", "reference_catalog_names", "supported_languages", "time_zone_catalog",
        "time_zone_geographic_mappings", "date_format_presets", "number_format_presets",
    ];

    private static readonly string[] ProjectionTables =
    [
        "tenants", "users", "user_presences", "teams", "team_memberships", "form_definitions", "form_records", "record_shares", "record_share_fields",
        "form_drafts", "field_options", "option_lists", "option_list_items", "form_relationship_definitions", "form_record_relationships",
        "upload_sessions", "file_attachments", "document_processing_jobs",
        "organization_brandings", "user_ui_preferences", "organization_security_policies", "organization_settings", "user_preferences",
        "field_protection_migrations", "field_protection_migration_items", "field_protection_reconciliations",
        // Phase C16: organization field concepts (designer-managed search metadata; never record data).
        "field_concepts",
        // Phase C16 (OD-AI-9): retention configuration, holds, proposals and runs (state columns change; never deleted by the runtime).
        "retention_policies", "legal_holds", "retention_purge_proposals", "retention_purge_runs",
        // C16-AIR-R08: per-item failed business disposal attempts (counter rows; never deleted by the runtime).
        "retention_item_attempts",
    ];

    /// <summary>
    /// Narrow column-level UPDATE on otherwise insert-only tables (G08 least privilege): a field's catalog label and
    /// description are editable metadata; its key, data type, classification and identity can never be changed by the
    /// runtime role, even by a compromised API process.
    /// </summary>
    private static readonly Dictionary<string, string[]> ColumnUpdateGrants = new(StringComparer.Ordinal)
    {
        // Phase C8: mutable state of an operation; schema-owned triggers additionally freeze completion fields once terminal and
        // allow authority_command_id / committed_authorization_revision to change only from NULL to a value.
        ["authority_command_operations"] =
        [
            "authority_command_id", "committed_authorization_revision", "operation_state_name", "operation_outcome_code", "rejection_reason_code",
            "evaluated_projection_revision", "projected_membership_revision", "projected_membership_present", "superseded_by_later_revision",
            "next_attempt_on", "attempt_count", "consecutive_error_count", "lease_owner_name", "lease_expires_on", "first_not_found_on",
            "needs_attention_flagged_on", "last_reconciliation_error_code", "late_commit_sweep_until", "late_commit_detected_on",
            "operation_reviewed_on", "operation_reviewed_by_user_id", "operation_completed_on", "operation_modified_on",
        ],
        // Phase C8 (R-2): the three state columns and the modification time; a schema-owned trigger refuses lowering the revision (I-3).
        ["team_membership_projection_states"] = ["projected_membership_present", "projected_membership_revision", "last_authority_command_operation_id", "projection_state_modified_on"],
        ["security_incidents"] =
        [
            "incident_status_name", "last_detected_on", "occurrence_count", "assigned_to_user_id", "resolution_explanation_text", "resolved_on", "resolved_by_user_id",
            "incident_revision", "incident_modified_on", "incident_modified_by_user_id",
        ],
        ["record_access_requests"] = ["request_status_name", "request_revision", "request_resolved_on", "resolved_by_user_id", "fulfilling_record_share_id", "fulfilling_security_command_id", "approval_updates_existing_share", "approval_linked_on", "approval_digest_hex"],
        ["user_notifications"] = ["notification_read_on", "notification_dismissed_on"],
        ["export_jobs"] =
        [
            "authority_export_authorization_id", "scope_digest_hex", "record_set_digest_hex", "export_job_state", "job_revision_number", "job_lease_owner_text", "job_lease_expires_on",
            "total_record_count", "processed_record_count", "publication_cursor_number", "committed_part_count", "artifact_plaintext_bytes", "exported_document_count", "manifest_sha256_hex",
            "last_error_code", "consecutive_failure_count", "invalidation_reason_code", "generation_deadline_on", "scope_expires_on", "ready_on", "expires_on", "terminal_on", "job_modified_on",
            // Phase C17: the challenged-record count the Authority returned at submission (the grant id and history flag are insert-only).
            "excluded_challenged_record_count",
            // BL-DOCSEC-01 DS-2a: the withheld-document hint, accumulated by each generation step.
            "withheld_document_count", "withheld_documents_json",
        ],
        ["export_job_records"] = ["export_job_part_id"],
        ["export_job_parts"] = ["wrapped_data_key_bytes", "part_committed_on", "part_purged_on"],
        ["import_jobs"] =
        [
            "target_form_version_id", "import_source_format", "import_job_state", "import_job_revision", "source_keyed_digest_hex", "source_digest_mac_key_version", "source_byte_length",
            "received_part_count", "parts_digest_hex", "mapping_configuration_json", "dry_run_digest_hex", "validator_rule_set_version", "sealed_job_seed_bytes", "job_seed_wrapped_key_bytes",
            "job_seed_key_reference", "job_seed_attempt_id", "job_seed_digest_hex", "authority_import_authorization_id", "owner_subject_kind", "owner_team_id", "duplicate_detection_enabled",
            "duplicate_resolution_json", "job_lease_owner_text", "job_lease_expires_on", "registration_attempt_number", "pacing_reserved_until", "item_count", "valid_item_count", "error_item_count", "excluded_item_count",
            "document_entry_count", "committed_item_count", "registered_only_item_count", "not_started_item_count", "rejected_document_count", "committed_document_version_count", "last_error_code",
            "state_reason_code", "consecutive_failure_count", "dry_run_completed_on", "approved_on", "expires_on", "terminal_on", "artifacts_erased_on", "ledger_reconciled_on", "approved_keyed_item_count", "evidence_reconciliation_attempt_count", "evidence_reconciliation_attempted_on", "evidence_reconciliation_stopped_on", "outcome_evidence_read_on", "job_modified_on",
            // BL-DOCSEC-01 DS-2a review M1: the archive source hints recorded by the dry run.
            "source_withheld_document_count", "source_manifest_sha256_hex",
        ],
        ["record_registration_abandonment_checks"] = ["abandonment_outcome_name", "abandonment_reason_code", "abandonment_security_command_id", "abandonment_checked_on", "abandonment_check_count", "business_cleanup_completed_on"],
        ["import_job_parts"] = ["wrapped_data_key_bytes", "encryption_key_reference", "ciphertext_byte_length", "plaintext_byte_length", "ciphertext_sha256_hex", "part_committed_on", "part_purged_on"],
        ["migration_import_jobs"] =
        [
            "migration_job_state", "migration_job_revision", "package_byte_length", "received_part_count", "source_organization_id", "is_cross_organization", "package_intent_name",
            "package_manifest_sha256", "source_export_job_id", "package_form_count", "package_version_count", "package_record_count", "package_history_revision_count", "package_document_count",
            "identity_claim_count", "identity_mapping_json", "identity_mapping_digest_hex", "identity_mapping_approved_on", "identity_mapping_approved_by_user_id", "approval_used_development_step_up",
            "migration_progress_json", "imported_form_count", "published_version_count", "imported_record_count", "imported_revision_count", "applied_owner_count", "ignored_claim_count",
            "failed_item_count", "skipped_document_count", "last_error_code", "job_modified_on", "terminal_on",
            // BL-DOCSEC-01 DS-2a review M1: the verified package's withheld count and the partial-package acknowledgement recorded at approval.
            "withheld_document_count", "acknowledged_partial_package_manifest_sha256_hex",
        ],
        ["migration_import_job_parts"] = ["wrapped_data_key_bytes", "encryption_key_reference", "ciphertext_byte_length", "plaintext_byte_length", "ciphertext_sha256_hex", "part_committed_on"],
        ["import_job_rows"] = ["row_outcome_code", "row_issue_codes_json", "created_form_record_id", "item_candidate_digest_hex", "duplicate_mac_key_version", "source_key_mac_hex", "document_entry_count", "committed_document_version_count", "row_modified_on"],
        ["organization_catalog_option_policies"] = ["row_version_state_name", "retired_by_organization_catalog_change_id", "row_version_resolved_on"],
        ["organization_list_configurations"] = ["row_version_state_name", "retired_by_organization_catalog_change_id", "row_version_resolved_on"],
        ["list_option_dependencies"] = ["row_version_state_name", "retired_by_organization_catalog_change_id", "row_version_resolved_on"],
        ["option_geographic_affinities"] = ["row_version_state_name", "retired_by_organization_catalog_change_id", "row_version_resolved_on"],
        ["organization_catalog_changes"] = ["change_state_name", "authority_security_command_id", "change_resolved_on", "change_resolved_by_user_id"],
        ["organization_setting_candidates"] = ["candidate_state_name", "candidate_resolved_on"],
        ["form_definition_translations"] = ["translated_form_definition_name", "translated_form_definition_description", "translation_source_digest", "modified_on", "modified_by_user_id", "translation_removed_on", "translation_removed_by_user_id"],
        ["field_definitions"] = ["field_display_name", "field_description", "field_definition_revision", "modified_on", "modified_by_user_id", "field_classification", "field_protection_mode", "protection_policy_revision", "protection_changed_on", "protection_changed_by_user_id", "protection_authority_command_id", "group_definition_id", "field_concept_id"],
    };

    public static void Apply(DbContext context, string runtimeRole)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!System.Text.RegularExpressions.Regex.IsMatch(runtimeRole, "^[a-z_][a-z0-9_]{0,62}$"))
        {
            throw new ArgumentException("runtime role must be a plain lowercase identifier", nameof(runtimeRole));
        }

        var statements = new List<string>
        {
            "REVOKE CREATE ON SCHEMA public FROM PUBLIC",
            $"GRANT USAGE ON SCHEMA public TO {runtimeRole}",
            $"REVOKE ALL ON ALL TABLES IN SCHEMA public FROM {runtimeRole}",
            $"GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {runtimeRole}",
        };
        statements.AddRange(ReadOnlyTables.Select(t => $"GRANT SELECT ON public.{t} TO {runtimeRole}"));
        statements.AddRange(InsertOnlyTables.Select(t => $"GRANT SELECT, INSERT ON public.{t} TO {runtimeRole}"));
        statements.AddRange(ProjectionTables.Select(t => $"GRANT SELECT, INSERT, UPDATE ON public.{t} TO {runtimeRole}"));
        statements.AddRange(ColumnUpdateGrants.Select(grant => $"GRANT UPDATE ({string.Join(", ", grant.Value)}) ON public.{grant.Key} TO {runtimeRole}"));
        statements.Add($"GRANT SELECT ON public.\"__EFMigrationsHistory\" TO {runtimeRole}");
        foreach (var statement in statements)
        {
#pragma warning disable EF1002 // identifiers validated above; never request input
            context.Database.ExecuteSqlRaw(statement);
#pragma warning restore EF1002
        }
    }
}

/// <summary>Design-time factory for <c>dotnet ef migrations</c>; never connects.</summary>
public sealed class BusinessDesignTimeFactory : IDesignTimeDbContextFactory<BusinessDbContext>
{
    public BusinessDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<BusinessDbContext>()
            .UseNpgsql("Host=design-time.invalid;Database=unused;Username=unused;Password=unused")
            .Options;
        return new BusinessDbContext(options);
    }
}
