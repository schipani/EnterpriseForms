namespace EnterpriseForms.Application.Common.Authority;

/// <summary>
/// BL-DOCSEC-01 DS-1: the abandon reason codes the business sends to the Authority (1..60 upper-case letters, digits or underscores).
/// They are recorded on the intent, never returned to a caller as an error code.
/// </summary>
public static class DocumentIntentAbandonReasons
{
    /// <summary>The uploader cancelled the upload, acknowledged its failure, or the session could not be recorded.</summary>
    public const string Cancelled = "UPLOAD_CANCELLED";
}
