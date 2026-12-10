namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>
/// Phase C12 (WP-0 §5 "Errors"): the export error codes the Authority returns. The business API maps them unchanged; every code is
/// stable and carries no value, file name or record content.
/// </summary>
public static class ExportErrorCodes
{
    /// <summary>403: <c>UpdateRecordExporters</c> named the actor as a subject to grant (G25 precedent; OD-C12-3 A).</summary>
    public const string SelfGrantRefused = "EXPORT_SELF_GRANT_REFUSED";

    /// <summary>422: <c>FullTenantAuthorized</c> and <c>MigrationPackage</c> are not available in C12 (OD-C12-2 A).</summary>
    public const string IntentNotAvailable = "EXPORT_INTENT_NOT_AVAILABLE";

    /// <summary>422: an unknown format, or an option the format does not offer (CSV: one form, no documents or related records).</summary>
    public const string FormatNotAvailable = "EXPORT_FORMAT_NOT_AVAILABLE";

    /// <summary>403: <c>export_records</c> is missing on at least one form of the resolved set (checked only after discoverability).</summary>
    public const string PermissionRequired = "EXPORT_PERMISSION_REQUIRED";

    /// <summary>404: the single non-enumerating answer for a scope the caller cannot fully discover, whatever the cause (§3.3).</summary>
    public const string ScopeNotAvailable = "EXPORT_SCOPE_NOT_AVAILABLE";

    /// <summary>422: the resolved set exceeds the bounds (§8).</summary>
    public const string ScopeTooLarge = "EXPORT_SCOPE_TOO_LARGE";

    /// <summary>404: no export authorization of this caller with this id or job (another user's, another organization's or none).</summary>
    public const string AuthorizationNotAvailable = "EXPORT_AUTHORIZATION_NOT_AVAILABLE";

    /// <summary>409: the authorization is bound to another session; the page offers "Resume here" (resume with step-up rebinds it).</summary>
    public const string ResumeRequired = "EXPORT_RESUME_REQUIRED";

    /// <summary>409: the authorization was revoked (cancelled, invalidated, expired by the sweeper).</summary>
    public const string AuthorizationRevoked = "EXPORT_AUTHORIZATION_REVOKED";

    /// <summary>410: past the generation deadline, <c>scopeExpiresOn</c> or the artifact expiry.</summary>
    public const string Expired = "EXPORT_EXPIRED";

    /// <summary>409: the re-resolved scope or record set differs from the authorization's (resume, replayed submission); the authorization is revoked.</summary>
    public const string ScopeChanged = "EXPORT_SCOPE_CHANGED";

    /// <summary>409: the operation needs a published export (download, signature) and there is none yet.</summary>
    public const string NotPublished = "EXPORT_NOT_READY";

    /// <summary>409: the job's publication is already bound with different inputs (bind once per job); the authorization is revoked.</summary>
    public const string PublicationConflict = "EXPORT_PUBLICATION_CONFLICT";

    /// <summary>422: the manifest claims something the Authority cannot confirm from its own facts (§3.8.1 checks 1-7); the authorization is revoked.</summary>
    public const string ManifestRejected = "EXPORT_MANIFEST_REJECTED";

    /// <summary>403: the download authorization is unknown, foreign, consumed, expired or bound to another session.</summary>
    public const string DownloadAuthorizationInvalid = "EXPORT_DOWNLOAD_AUTHORIZATION_INVALID";

    /// <summary>401: the presented session is not a live session of the caller (logout, expiry, revocation, another identity).</summary>
    public const string SessionInvalid = "EXPORT_SESSION_INVALID";

    /// <summary>422: a selected field has no Authority-registered classification in any published version of the exported forms (C12 review finding 5).</summary>
    public const string FieldNotExportable = "EXPORT_FIELD_NOT_EXPORTABLE";

    /// <summary>503: the export manifest seal provider is not available here (outside Development/Testing until PRD-3); exports fail closed at publication.</summary>
    public const string SealUnavailable = "EXPORT_MANIFEST_SEAL_UNAVAILABLE";

    /// <summary>
    /// 422 (BL-DOCSEC-01 DS-2a WP-D, C-255): an export that promises every retained document version (FullTenantAuthorized,
    /// MigrationPackage, offboarding) met an accepted attachment leaf without a version number (accepted before C10 WP8). The version set
    /// cannot be proven complete, so the export fails closed; nothing is inferred, fabricated or exempted (format §4.3).
    /// </summary>
    public const string RetainedVersionEvidenceMissing = "RETAINED_VERSION_EVIDENCE_MISSING";

    /// <summary>422 (WP-D): a record's accepted history is longer than <c>Exports:MaximumRetainedVersionHistoryCommits</c>; the export fails closed.</summary>
    public const string RetainedVersionInventoryBoundExceeded = "RETAINED_VERSION_INVENTORY_BOUND_EXCEEDED";

    /// <summary>
    /// 422 (WP-D review M3): the retained-version inventory of one publication (all its records together) needs more accepted commits or
    /// attachment leaves than <c>Exports:MaximumRetainedVersionCommitsPerPublication</c> / <c>MaximumRetainedVersionLeavesPerPublication</c>
    /// allow. The export fails closed (the publication runs under the organization lock, so its work is bounded); a narrower scope (one form)
    /// or a reviewed configuration change is the remedy. Nothing is truncated.
    /// </summary>
    public const string RetainedVersionInventoryBudgetExceeded = "RETAINED_VERSION_INVENTORY_BUDGET_EXCEEDED";
}
