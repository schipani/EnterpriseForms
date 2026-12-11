using System.Collections.Concurrent;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// BL-DOCSEC-01 DS-1: a recording stand-in for the Authority's document-security routes. Every intent and release is recorded; refusals
/// and failures are injected per attachment or per call. By default it behaves as the DS-1 Authority does for Secured documents: intents
/// allocate a new id (a replacement keeps the replaced id), and every release is a Secured release at registration revision 0.
/// </summary>
internal sealed class BlDocSec01DocumentSecurityFake : IDocumentSecurityAuthority
{
    public ConcurrentQueue<RegisterDocumentIntentRequest> Registrations { get; } = new();

    public ConcurrentQueue<BindDocumentIntentContentRequest> Bindings { get; } = new();

    public ConcurrentQueue<AbandonDocumentIntentRequest> Abandonments { get; } = new();

    public ConcurrentQueue<AuthorizeDocumentContentReleaseRequest> Releases { get; } = new();

    /// <summary>Refusal code per attachment (the decision is returned unreleased with this code).</summary>
    public ConcurrentDictionary<Guid, string> ReleaseRefusals { get; } = new();

    /// <summary>The current version a release reports per attachment (a document replaced since it was read); otherwise the requested one.</summary>
    public ConcurrentDictionary<Guid, int> CurrentVersions { get; } = new();

    /// <summary>Thrown by the next registration (an unavailable or refusing Authority).</summary>
    public Exception? RegisterThrows { get; set; }

    /// <summary>Thrown by every release decision while set (an unavailable Authority).</summary>
    public Exception? ReleaseThrows { get; set; }

    /// <summary>Thrown by every bind while set.</summary>
    public Exception? BindThrows { get; set; }

    /// <summary>The level and registration revision every release reports (unless <see cref="Levels"/> names the attachment).</summary>
    public (string Level, long Revision) Level { get; set; } = (DocumentSecurityLevels.Secured, 0);

    /// <summary>BL-DOCSEC-01 DS-2a: the level and registration revision per attachment (overrides <see cref="Level"/>).</summary>
    public ConcurrentDictionary<Guid, (string Level, long Revision)> Levels { get; } = new();

    /// <summary>DS-2a review m8: the level per (attachment, version) of a retained-version request (overrides <see cref="Levels"/>).</summary>
    public ConcurrentDictionary<(Guid FileAttachmentId, int VersionNumber), (string Level, long Revision)> VersionLevels { get; } = new();

    private (string Level, long Revision) LevelOf(Guid fileAttachmentId) => Levels.TryGetValue(fileAttachmentId, out var level) ? level : Level;

    private (string Level, long Revision) LevelOf(Guid fileAttachmentId, int? versionNumber) =>
        versionNumber is { } version && VersionLevels.TryGetValue((fileAttachmentId, version), out var level) ? level : LevelOf(fileAttachmentId);

    public string Token { get; } = Convert.ToBase64String(Guid.NewGuid().ToByteArray());

    public List<Guid> AllocatedIds { get; } = [];

    public Task<DocumentAttachmentIntentResult> RegisterDocumentIntentAsync(DelegatedUserContext user, RegisterDocumentIntentRequest request, CancellationToken cancellationToken)
    {
        if (RegisterThrows is { } thrown)
        {
            RegisterThrows = null;
            throw thrown;
        }

        Registrations.Enqueue(request);
        var id = request.ReplacesFileAttachmentId is { } replaced && !request.RestoreIntoNewAttachment ? replaced : Guid.CreateVersion7();
        lock (AllocatedIds)
        {
            AllocatedIds.Add(id);
        }

        var interactive = request.IntentKind is DocumentIntentKinds.NewDocument or DocumentIntentKinds.Replacement;
        return Task.FromResult(new DocumentAttachmentIntentResult(Guid.CreateVersion7(), id, request.IntentKind, DocumentSecurityLevels.Secured, interactive ? Token : null,
            !interactive, request.ReplacesFileAttachmentId is null ? null : 1, DateTimeOffset.UtcNow.AddHours(48), 1, null));
    }

    public Task<DocumentAttachmentIntentState> BindDocumentIntentContentAsync(DelegatedUserContext user, BindDocumentIntentContentRequest request, CancellationToken cancellationToken)
    {
        if (BindThrows is { } thrown)
        {
            throw thrown;
        }

        if (request.IntentTokenBase64 != Token)
        {
            throw new AuthorityClientException(DocumentSecurityErrorCodes.IntentTokenInvalid, 403, false);
        }

        Bindings.Enqueue(request);
        return Task.FromResult(new DocumentAttachmentIntentState(request.DocumentAttachmentIntentId, Guid.Empty, "Open", true, DateTimeOffset.UtcNow.AddHours(48)));
    }

    public Task<DocumentAttachmentIntentState> AbandonDocumentIntentAsync(DelegatedUserContext user, AbandonDocumentIntentRequest request, CancellationToken cancellationToken)
    {
        Abandonments.Enqueue(request);
        return Task.FromResult(new DocumentAttachmentIntentState(request.DocumentAttachmentIntentId, Guid.Empty, "Abandoned", false, DateTimeOffset.UtcNow));
    }

    public Task<DocumentContentReleaseDecision> AuthorizeDocumentContentReleaseAsync(DelegatedUserContext user, AuthorizeDocumentContentReleaseRequest request, CancellationToken cancellationToken)
    {
        Releases.Enqueue(request);
        if (ReleaseThrows is { } thrown)
        {
            throw thrown;
        }

        var level = LevelOf(request.FileAttachmentId, request.AttachmentVersionNumber);
        if (ReleaseRefusals.TryGetValue(request.FileAttachmentId, out var code))
        {
            return Task.FromResult(new DocumentContentReleaseDecision(false, code, level.Level, level.Revision, 1, 1, Guid.CreateVersion7(), request.FormRecordId, request.FileAttachmentId, request.AttachmentVersionNumber));
        }

        if (request.ReleasePurpose == DocumentContentReleasePurposes.ExportDownload
            && (request.RecordedDocumentSecurityLevel != level.Level || request.RecordedRegistrationRevision != level.Revision))
        {
            return Task.FromResult(new DocumentContentReleaseDecision(false, DocumentSecurityErrorCodes.ExportDocumentSecurityChanged, level.Level, level.Revision, 1, 1, Guid.CreateVersion7(), request.FormRecordId, request.FileAttachmentId, request.AttachmentVersionNumber));
        }

        var version = request.AttachmentVersionNumber ?? (CurrentVersions.TryGetValue(request.FileAttachmentId, out var current) ? current : null);
        return Task.FromResult(new DocumentContentReleaseDecision(level.Level == DocumentSecurityLevels.Secured, level.Level == DocumentSecurityLevels.Secured ? null : DocumentSecurityErrorCodes.WithheldFromExport,
            level.Level, level.Revision, 1, 1, Guid.CreateVersion7(), request.FormRecordId, request.FileAttachmentId, version));
    }

    /// <summary>The policy every read returns (the default policy at authorization revision 1 unless set).</summary>
    public Func<Guid, DocumentSecurityPolicyView> Policy { get; set; } = organizationId =>
        new DocumentSecurityPolicyView(organizationId, [DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, 0, "IntentsRecorded", null, null, [DocumentSecurityLevels.Secured], true, 1);

    /// <summary>Thrown by every policy read and impact preview while set (a refusing or unavailable Authority).</summary>
    public Exception? PolicyThrows { get; set; }

    public ConcurrentQueue<DocumentSecurityPolicyImpactRequest> ImpactPreviews { get; } = new();

    public Task<DocumentSecurityPolicyView> GetDocumentSecurityPolicyAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken) =>
        PolicyThrows is { } thrown ? Task.FromException<DocumentSecurityPolicyView>(thrown) : Task.FromResult(Policy(organizationId));

    public Task<DocumentSecurityPolicyImpactPreview> PreviewDocumentSecurityPolicyImpactAsync(DelegatedUserContext user, Guid organizationId, DocumentSecurityPolicyImpactRequest request, CancellationToken cancellationToken)
    {
        ImpactPreviews.Enqueue(request);
        return PolicyThrows is { } thrown ? Task.FromException<DocumentSecurityPolicyImpactPreview>(thrown) : Task.FromResult(new DocumentSecurityPolicyImpactPreview(1, 0, 2, 0, null));
    }
    // ---- BL-DOCSEC-01 DS-2b: the PIN routes ----

    public ConcurrentQueue<VerifyDocumentPinRequest> Verifications { get; } = new();

    /// <summary>Thrown by the next verification or state read while set.</summary>
    public Exception? PinThrows { get; set; }

    public Func<Guid, DocumentPinState> PinState { get; set; } = attachment => new DocumentPinState(Guid.Empty, Guid.Empty, attachment, DocumentSecurityLevels.Protected, "Active", 3, true, null, null, false, 21);

    public Task<DocumentUnlockResult> VerifyDocumentPinAsync(DelegatedUserContext user, VerifyDocumentPinRequest request, CancellationToken cancellationToken)
    {
        Verifications.Enqueue(request);
        return PinThrows is { } thrown ? Task.FromException<DocumentUnlockResult>(thrown) : Task.FromResult(new DocumentUnlockResult(Guid.CreateVersion7(), DateTimeOffset.UtcNow.AddMinutes(15), 21));
    }

    public Task<DocumentPinState> GetDocumentPinStateAsync(DelegatedUserContext user, Guid organizationId, Guid formRecordId, Guid fileAttachmentId, CancellationToken cancellationToken) =>
        PinThrows is { } thrown ? Task.FromException<DocumentPinState>(thrown) : Task.FromResult(PinState(fileAttachmentId) with { OrganizationId = organizationId, FormRecordId = formRecordId });
}
