using System.Collections.Concurrent;
using System.Text.Json;
using EnterpriseForms.Api.Features.Organizations;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Documents.UploadSessions;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.Organizations;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Documents;
using Microsoft.AspNetCore.Http;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C14FormsWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§9.2, §9.4, §5.2 step 4, §11): the layout's document-security settings and their publication; the organization
/// policy routes (owner, step-up, If-Match, idempotency key, all decided by the Authority); content binding of an interactive upload (the
/// token is forwarded, never stored or logged); and the abandonment of an intent when an upload is cancelled or its failure acknowledged.
/// </summary>
public sealed class BlDocSec01FoundationTests
{
    /// <summary>The Authority's refusal of a loosening without step-up (AuthorizationAuthority.Contracts V1 <c>LooseningRequiresStepUp</c>).</summary>
    private const string LooseningStepUpRequired = "DOCUMENT_SECURITY_LOOSENING_STEP_UP_REQUIRED";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- layout settings (§9.4) ----

    [Theory]
    [InlineData("""{"permittedDocumentSecurityLevels":["Secured","Protected"],"minimumDocumentSecurityLevel":"Secured","defaultDocumentSecurityLevel":"Secured"}""", "Secured,Protected", "Secured", "Secured")]
    [InlineData("""{"permittedDocumentSecurityLevels":["Protected","Secured"],"minimumDocumentSecurityLevel":"Secured","defaultDocumentSecurityLevel":"Protected"}""", "Secured,Protected", "Secured", "Protected")]
    [InlineData("""{"permittedDocumentSecurityLevels":["Protected"],"minimumDocumentSecurityLevel":"Protected","defaultDocumentSecurityLevel":"Protected"}""", "Protected", "Protected", "Protected")]
    // §9.4: the minimum may be below the lowest permitted level (it governs existing documents).
    [InlineData("""{"permittedDocumentSecurityLevels":["Protected"],"minimumDocumentSecurityLevel":"Secured","defaultDocumentSecurityLevel":"Protected"}""", "Protected", "Secured", "Protected")]
    public void ValidDocumentSecuritySettingsParseInRankOrder(string settings, string permitted, string minimum, string defaultLevel)
    {
        var parsed = FormLayoutCodec.ParseDocumentSecurity(Element(settings))!;
        Assert.Equal((permitted, minimum, defaultLevel), (string.Join(',', parsed.PermittedDocumentSecurityLevels), parsed.MinimumDocumentSecurityLevel, parsed.DefaultDocumentSecurityLevel));
    }

    [Fact]
    public void AbsentSettingsKeepThePreFeatureDefault()
    {
        Assert.Null(FormLayoutCodec.ParseDocumentSecurity(JsonDocument.Parse("""{"kind":"documentCollection"}""").RootElement.Clone()));
        Assert.Null(FormLayoutCodec.ParseDocumentSecurity(JsonDocument.Parse("""{"kind":"documentCollection","documentSecurity":null}""").RootElement.Clone()));
    }

    [Theory]
    [InlineData("""{"permittedDocumentSecurityLevels":[],"minimumDocumentSecurityLevel":"Secured","defaultDocumentSecurityLevel":"Secured"}""")]
    [InlineData("""{"permittedDocumentSecurityLevels":["Sealed"],"minimumDocumentSecurityLevel":"Sealed","defaultDocumentSecurityLevel":"Sealed"}""")]
    [InlineData("""{"permittedDocumentSecurityLevels":["Secured","Sealed"],"minimumDocumentSecurityLevel":"Secured","defaultDocumentSecurityLevel":"Secured"}""")]
    [InlineData("""{"permittedDocumentSecurityLevels":["Confidential"],"minimumDocumentSecurityLevel":"Secured","defaultDocumentSecurityLevel":"Secured"}""")]
    [InlineData("""{"permittedDocumentSecurityLevels":["Secured","Secured"],"minimumDocumentSecurityLevel":"Secured","defaultDocumentSecurityLevel":"Secured"}""")]
    [InlineData("""{"permittedDocumentSecurityLevels":["Secured","Protected"],"minimumDocumentSecurityLevel":"Protected","defaultDocumentSecurityLevel":"Protected"}""")]
    [InlineData("""{"permittedDocumentSecurityLevels":["Protected"],"minimumDocumentSecurityLevel":"Secured","defaultDocumentSecurityLevel":"Secured"}""")]
    [InlineData("""{"permittedDocumentSecurityLevels":["Secured"],"defaultDocumentSecurityLevel":"Secured"}""")]
    [InlineData("""{"permittedDocumentSecurityLevels":["Secured"],"minimumDocumentSecurityLevel":"Secured"}""")]
    [InlineData("""{"minimumDocumentSecurityLevel":"Secured","defaultDocumentSecurityLevel":"Secured"}""")]
    [InlineData("""["Secured"]""")]
    public void InvalidDocumentSecuritySettingsAreRefusedWithTheirReason(string settings)
    {
        var refusal = Assert.Throws<BusinessException>(() => FormLayoutCodec.ParseDocumentSecurity(Element(settings)));
        Assert.Equal(("LAYOUT_INVALID", 422, "DOCUMENT_SECURITY_SETTINGS_INVALID"), (refusal.ErrorCode, refusal.HttpStatusCode, refusal.Reason?.ReasonCode));
    }

    [Fact]
    public void DocumentSecurityOnAnythingButADocumentCollectionIsRefused()
    {
        var layout = DraftLayout().Replace("\"label\":\"Notes\"", "\"label\":\"Notes\"," + SecuredOnly, StringComparison.Ordinal);
        var refusal = Assert.Throws<BusinessException>(() => FormLayoutCodec.Parse(layout));
        Assert.Equal("DOCUMENT_SECURITY_SETTINGS_INVALID", refusal.Reason?.ReasonCode);
    }

    [Fact]
    public void SettingsSurviveTheLayoutRoundTripAndAbsentSettingsAddNoBytes()
    {
        var without = FormLayoutCodec.Parse(DraftLayout());
        Assert.DoesNotContain("documentSecurity", FormLayoutCodec.Serialize(without), StringComparison.Ordinal);

        var with = FormLayoutCodec.Parse(WithFilesSettings(SecuredOnly));
        var files = with.Elements.Single(e => e.FieldDefinitionId == FilesField);
        Assert.Equal([DocumentSecurityLevels.Secured], files.DocumentSecurity!.PermittedDocumentSecurityLevels);
        var reparsed = FormLayoutCodec.Parse(FormLayoutCodec.Serialize(with)).Elements.Single(e => e.FieldDefinitionId == FilesField);
        Assert.Equal(files.DocumentSecurity.PermittedDocumentSecurityLevels, reparsed.DocumentSecurity!.PermittedDocumentSecurityLevels);
    }

    // ---- publication (§9.2) ----

    [Fact]
    public async Task PublicationRegistersTheSettingsOfTheFileFieldOnlyAndAddsNoStepUpUnlessAsked()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, WithFilesSettings(SecuredOnly));
        await world.PublishAsync(handlers, "v1");

        var registration = world.Registrations.Single();
        Assert.False(registration.TryGetProperty("step_up_evidence", out _)); // unchanged Prepare bytes without step-up
        var fields = registration.GetProperty("fields").EnumerateArray().ToList();
        var files = fields.Single(f => f.GetProperty("field_definition_id").GetGuid() == FilesField).GetProperty("document_security");
        Assert.Equal(["Secured"], files.GetProperty("permitted_document_security_levels").EnumerateArray().Select(l => l.GetString()).ToArray());
        Assert.Equal(("Secured", "Secured"), (files.GetProperty("minimum_document_security_level").GetString(), files.GetProperty("default_document_security_level").GetString()));
        Assert.All(fields.Where(f => f.GetProperty("field_definition_id").GetGuid() != FilesField), f => Assert.False(f.TryGetProperty("document_security", out _)));
    }

    [Fact]
    public async Task ALayoutWithoutSettingsRegistersNoDocumentSecurityMember()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, DraftLayout());
        await world.PublishAsync(handlers, "v1");
        Assert.All(world.Registrations.Single().GetProperty("fields").EnumerateArray(), f => Assert.False(f.TryGetProperty("document_security", out _)));
    }

    [Fact]
    public async Task ALooseningWithoutStepUpIsRefusedByTheAuthorityAndWithStepUpItsEvidenceIsPresented()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, WithFilesSettings(ProtectedOnly));
        await world.PublishAsync(handlers, "v1 protected only");

        // The Authority (not the business) decides what a loosening is; the business presents step-up evidence only when asked to.
        world.PrepareRefusal = payload => payload.TryGetProperty("step_up_evidence", out _) ? null : new AuthorityClientException(LooseningStepUpRequired, 403, false, "step-up required");
        await world.SaveAsync(handlers, WithFilesSettings(BothLevels));
        var refusal = await Assert.ThrowsAsync<BusinessException>(() => world.PublishAsync(handlers, "v2 loosened"));
        Assert.Equal((LooseningStepUpRequired, 403), (refusal.ErrorCode, refusal.HttpStatusCode));
        Assert.Single(world.Registrations);

        await handlers.PublishAsync(Context, world.Definition.FormDefinitionId, new PublishFormRequest(world.Draft!.DraftRevision, world.Versions.Count, "v2 loosened with step-up", UseDevelopmentStepUp: true), Ct);
        Assert.Equal(2, world.Registrations.Count);
        Assert.Equal("synthetic-development-step-up", world.Registrations[1].GetProperty("step_up_evidence").GetString());
    }

    // ---- organization policy (§9.4) ----

    [Fact]
    public async Task APolicyChangeIsTheAuthoritysCommandWithStepUpRevisionAndIdempotencyKey()
    {
        var (handlers, security, commands) = PolicyHandlers();
        security.Policy = org => new DocumentSecurityPolicyView(org, ["Secured", "Protected"], "Secured", 4, "IntentsRecorded", null, null, ["Secured", "Protected"], false, 12);

        var response = await handlers.UpdateAsync(Owner(), new UpdateDocumentSecurityPolicyRequest(["Secured", "Protected"], "Secured", " tighten ", UseDevelopmentStepUp: true), 4, "key-0001-abcdef", Ct);

        var (request, key) = Assert.Single(commands);
        Assert.Equal(SecurityCommandKind.UpdateDocumentSecurityPolicy, request.CommandKind);
        Assert.Equal((ProtectedResourceKind.Organization, request.OrganizationId), (request.Resource.ResourceKind, request.Resource.ResourceId));
        Assert.Equal(12, request.ExpectedAuthorizationRevision);
        Assert.Equal("tighten", request.ChangeReason);
        Assert.Equal("document-security-policy:key-0001-abcdef", key);
        var payload = request.CommandPayload;
        Assert.Equal(["Secured", "Protected"], payload.GetProperty("permitted_document_security_levels").EnumerateArray().Select(l => l.GetString()).ToArray());
        Assert.Equal("Secured", payload.GetProperty("minimum_document_security_level").GetString());
        Assert.Equal(4, payload.GetProperty("expected_document_security_policy_revision").GetInt64());
        Assert.Equal("synthetic-development-step-up", payload.GetProperty("step_up_evidence").GetString());
        Assert.Equal(4, response.DocumentSecurityPolicyRevision);
    }

    [Fact]
    public async Task WithoutStepUpThePayloadCarriesNoEvidenceAndTheAuthoritysRefusalPassesThrough()
    {
        var (handlers, _, commands) = PolicyHandlers(new AuthorityClientException("STEP_UP_REQUIRED", 403, false, "step-up required"));
        var refusal = await Assert.ThrowsAsync<AuthorityClientException>(() => handlers.UpdateAsync(Owner(), new UpdateDocumentSecurityPolicyRequest(["Secured"], "Secured"), 0, "key-0002-abcdef", Ct));
        Assert.Equal(("STEP_UP_REQUIRED", 403), (refusal.ErrorCode, refusal.HttpStatusCode));
        Assert.False(Assert.Single(commands).Request.CommandPayload.TryGetProperty("step_up_evidence", out _));
    }

    [Fact]
    public async Task AStaleIfMatchRevisionIsTheAuthoritys412()
    {
        var (handlers, _, _) = PolicyHandlers(new AuthorityClientException(DocumentSecurityErrorCodes.PolicyRevisionStale, 412, false, "stale"));
        var refusal = await Assert.ThrowsAsync<AuthorityClientException>(() => handlers.UpdateAsync(Owner(), new UpdateDocumentSecurityPolicyRequest(["Secured"], "Secured", UseDevelopmentStepUp: true), 3, "key-0003-abcdef", Ct));
        Assert.Equal((DocumentSecurityErrorCodes.PolicyRevisionStale, 412), (refusal.ErrorCode, refusal.HttpStatusCode));
    }

    [Fact]
    public async Task ANonOwnerReadAndAnUnavailableAuthorityFailClosed()
    {
        var (handlers, security, commands) = PolicyHandlers();
        security.PolicyThrows = new AuthorityClientException("FORBIDDEN", 403, false, "organization owner only");
        var forbidden = await Assert.ThrowsAsync<BusinessException>(() => handlers.GetAsync(Owner(), Ct));
        Assert.Equal(("FORBIDDEN", 403), (forbidden.ErrorCode, forbidden.HttpStatusCode));
        var refusedChange = await Assert.ThrowsAsync<BusinessException>(() => handlers.UpdateAsync(Owner(), new UpdateDocumentSecurityPolicyRequest(["Secured"], "Secured", UseDevelopmentStepUp: true), 0, "key-0004-abcdef", Ct));
        Assert.Equal(403, refusedChange.HttpStatusCode);
        Assert.Empty(commands); // nothing submitted

        security.PolicyThrows = new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        var unavailable = await Assert.ThrowsAsync<BusinessException>(() => handlers.PreviewImpactAsync(Owner(), new PreviewDocumentSecurityPolicyImpactRequest(["Secured"], "Secured"), Ct));
        Assert.Equal(("AUTHORITY_UNAVAILABLE", 503), (unavailable.ErrorCode, unavailable.HttpStatusCode));
    }

    [Theory]
    [InlineData(null, "Secured")]
    [InlineData(new string[0], "Secured")]
    [InlineData(new[] { "Secured", "Protected", "Sealed", "Secured" }, "Secured")]
    [InlineData(new[] { "Secured" }, null)]
    [InlineData(new[] { " " }, "Secured")]
    public async Task AMalformedProposalIsRefusedBeforeTheAuthorityIsAsked(string[]? levels, string? minimum)
    {
        var (handlers, security, commands) = PolicyHandlers();
        var refusal = await Assert.ThrowsAsync<BusinessException>(() => handlers.UpdateAsync(Owner(), new UpdateDocumentSecurityPolicyRequest(levels, minimum, UseDevelopmentStepUp: true), 0, "key-0005-abcdef", Ct));
        Assert.Equal(("INVALID_REQUEST", 422), (refusal.ErrorCode, refusal.HttpStatusCode));
        await Assert.ThrowsAsync<BusinessException>(() => handlers.PreviewImpactAsync(Owner(), new PreviewDocumentSecurityPolicyImpactRequest(levels, minimum), Ct));
        Assert.Empty(commands);
        Assert.Empty(security.ImpactPreviews);
    }

    [Fact]
    public async Task TheImpactPreviewForwardsTheProposalAndReturnsCountsOnly()
    {
        var (handlers, security, commands) = PolicyHandlers();
        var preview = await handlers.PreviewImpactAsync(Owner(), new PreviewDocumentSecurityPolicyImpactRequest(["Protected"], "Protected"), Ct);
        var forwarded = Assert.Single(security.ImpactPreviews);
        Assert.Equal(["Protected"], forwarded.PermittedDocumentSecurityLevels);
        Assert.Equal("Protected", forwarded.MinimumDocumentSecurityLevel);
        Assert.Equal((1, 0, 2), (preview.FieldsWithChangedEffectiveSettings, preview.FieldsAcceptingNoNewDocuments, preview.DocumentsBelowNewMinimum));
        Assert.Empty(commands);
    }

    [Theory]
    [InlineData(null, 428, "PRECONDITION_REQUIRED", 0)]
    [InlineData("", 428, "PRECONDITION_REQUIRED", 0)]
    [InlineData("*", 412, "PRECONDITION_FAILED", 0)]
    [InlineData("W/\"3\"", 412, "PRECONDITION_FAILED", 0)]
    [InlineData("\"abc\"", 412, "PRECONDITION_FAILED", 0)]
    [InlineData("\"-1\"", 412, "PRECONDITION_FAILED", 0)]
    [InlineData("\"7\"", 0, null, 7)]
    [InlineData("\"0\"", 0, null, 0)]
    public void IfMatchNamesThePolicyRevision(string? header, int status, string? code, long revision)
    {
        var http = new DefaultHttpContext();
        if (header is not null)
        {
            http.Request.Headers.IfMatch = header;
        }

        if (code is null)
        {
            Assert.Equal(revision, OrganizationDocumentSecurityEndpoints.RequireIfMatch(http));
            return;
        }

        var refusal = Assert.Throws<BusinessException>(() => OrganizationDocumentSecurityEndpoints.RequireIfMatch(http));
        Assert.Equal((code, status), (refusal.ErrorCode, refusal.HttpStatusCode));
    }

    // ---- content binding (§5.2 step 4) and abandonment ----

    [Theory]
    [InlineData("abc", "token")]
    [InlineData("zz00000000000000000000000000000000000000000000000000000000000000", "token")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000", "")]
    public async Task AMalformedBindingIsRefusedBeforeAnythingIsRead(string digest, string token)
    {
        var security = new BlDocSec01DocumentSecurityFake();
        var handlers = Uploads(Proxy<IBusinessStore>((m, _) => throw new InvalidOperationException("the store must not be read: " + m.Name)), security);
        var refusal = await Assert.ThrowsAsync<BusinessException>(() => handlers.BindContentAsync(Uploader, Guid.CreateVersion7(), new BindUploadContentRequest(token, digest), Ct));
        Assert.Equal(("INVALID_REQUEST", 422, "UPLOAD_CONTENT_BINDING_INVALID"), (refusal.ErrorCode, refusal.HttpStatusCode, refusal.Reason?.ReasonCode));
        Assert.Empty(security.Bindings);
    }

    [Fact]
    public async Task TheBindingForwardsTheTokenAndTheLowerCaseDigestAfterEveryChunk()
    {
        var security = new BlDocSec01DocumentSecurityFake();
        var session = Session(received: true);
        var handlers = Uploads(SessionStore(session), security);
        var digest = new string('A', 64);

        var response = await handlers.BindContentAsync(Uploader, session.UploadSessionId, new BindUploadContentRequest(security.Token, digest), Ct);

        var bound = Assert.Single(security.Bindings);
        Assert.Equal((session.AuthorityDocumentIntentId!.Value, new string('a', 64), security.Token), (bound.DocumentAttachmentIntentId, bound.ContentSha256Hex, bound.IntentTokenBase64));
        Assert.True(response.DocumentContentBound);
        Assert.Null(response.DocumentIntentToken); // the token is never echoed back
    }

    [Fact]
    public async Task AWrongTokenIsTheAuthoritysRefusal()
    {
        var security = new BlDocSec01DocumentSecurityFake();
        var session = Session(received: true);
        var refusal = await Assert.ThrowsAsync<BusinessException>(() => Uploads(SessionStore(session), security).BindContentAsync(Uploader, session.UploadSessionId, new BindUploadContentRequest("d3Jvbmc=", new string('a', 64)), Ct));
        Assert.Equal((DocumentSecurityErrorCodes.IntentTokenInvalid, 403), (refusal.ErrorCode, refusal.HttpStatusCode));
        Assert.Empty(security.Bindings);
    }

    [Fact]
    public async Task ABindingBeforeTheLastChunkOrWithoutAnIntentIsRefused()
    {
        var security = new BlDocSec01DocumentSecurityFake();
        var partial = Session(received: false);
        var early = await Assert.ThrowsAsync<BusinessException>(() => Uploads(SessionStore(partial), security).BindContentAsync(Uploader, partial.UploadSessionId, new BindUploadContentRequest(security.Token, new string('a', 64)), Ct));
        Assert.Equal(("UPLOAD_INCOMPLETE", 409), (early.ErrorCode, early.HttpStatusCode));

        var legacy = Session(received: true);
        legacy.AuthorityDocumentIntentId = null;
        var noIntent = await Assert.ThrowsAsync<BusinessException>(() => Uploads(SessionStore(legacy), security).BindContentAsync(Uploader, legacy.UploadSessionId, new BindUploadContentRequest(security.Token, new string('a', 64)), Ct));
        Assert.Equal((DocumentSecurityErrorCodes.IntentInvalid, 409), (noIntent.ErrorCode, noIntent.HttpStatusCode));

        var other = Session(received: true);
        other.OwnerUserId = Guid.CreateVersion7();
        var hidden = await Assert.ThrowsAsync<BusinessException>(() => Uploads(SessionStore(other), security).BindContentAsync(Uploader, other.UploadSessionId, new BindUploadContentRequest(security.Token, new string('a', 64)), Ct));
        Assert.Equal(404, hidden.HttpStatusCode);
        Assert.Empty(security.Bindings);
    }

    [Theory]
    [InlineData(UploadSessionStates.Open)]
    [InlineData(UploadSessionStates.Completed)]
    [InlineData(UploadSessionStates.Failed)]
    [InlineData(UploadSessionStates.Rejected)]
    public async Task CancellingOrAcknowledgingAFailureAbandonsTheIntent(string state)
    {
        var security = new BlDocSec01DocumentSecurityFake();
        var session = Session(received: true);
        session.SessionState = state;
        await Uploads(SessionStore(session), security).CancelAsync(Uploader, session.UploadSessionId, Ct);
        var abandoned = Assert.Single(security.Abandonments);
        Assert.Equal((session.AuthorityDocumentIntentId!.Value, DocumentIntentAbandonReasons.Cancelled), (abandoned.DocumentAttachmentIntentId, abandoned.AbandonReasonCode));
    }

    [Fact]
    public async Task AReadyUploadKeepsItsIntent()
    {
        var security = new BlDocSec01DocumentSecurityFake();
        var session = Session(received: true);
        session.SessionState = UploadSessionStates.Cancelled;
        await Uploads(SessionStore(session), security).CancelAsync(Uploader, session.UploadSessionId, Ct);
        Assert.Empty(security.Abandonments);
    }

    [Fact]
    public void TheIntentTokenIsNeverPersistedOrPrinted()
    {
        // BusinessDb: the session entity has no member that could hold a token.
        Assert.DoesNotContain(typeof(UploadSession).GetProperties(), p => p.Name.Contains("Token", StringComparison.OrdinalIgnoreCase));

        const string token = "c2VjcmV0LWludGVudC10b2tlbg==";
        var printed = new object[]
        {
            new UploadSessionResponse(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "evidence.pdf", 10, 8, 2, [], 0, "Open", null, "Uploading", DateTimeOffset.UtcNow, null, null, null) { DocumentIntentToken = token },
            new BindUploadContentRequest(token, new string('a', 64)),
            new BindDocumentIntentContentRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), token, new string('a', 64)),
            new DocumentAttachmentIntentResult(Guid.CreateVersion7(), Guid.CreateVersion7(), DocumentIntentKinds.NewDocument, DocumentSecurityLevels.Secured, token, false, null, DateTimeOffset.UtcNow, 1, null),
        };
        Assert.All(printed, o =>
        {
            Assert.DoesNotContain(token, o.ToString()!, StringComparison.Ordinal);
            Assert.Contains("[redacted]", o.ToString()!, StringComparison.Ordinal);
        });
    }

    // ---- review 2: retention code (B-m1) and the export decision's identity (B-m4) ----

    [Fact]
    public void AVersionDisposedByRetentionKeepsTheExistingBusinessCodeStatusAndText()
    {
        var fromError = Assert.IsType<BusinessException>(DocumentSecurityRefusals.ToBusiness(new AuthorityClientException(DocumentSecurityErrorCodes.VersionDisposedByRetention, 410, false, "authority text")));
        var fromDecision = DocumentContentRelease.Refused(DocumentSecurityErrorCodes.VersionDisposedByRetention);
        Assert.All(new[] { fromError, fromDecision }, e =>
            Assert.Equal(("CONTENT_DISPOSED_BY_RETENTION", 410, "this earlier document version was disposed by retention"), (e.ErrorCode, e.HttpStatusCode, e.Message)));
    }

    [Theory]
    [InlineData("record")]
    [InlineData("attachment")]
    [InlineData("version")]
    [InlineData("current-for-retained")]
    public async Task AnExportReadRefusesAReleasedDecisionAboutAnotherDocument(string mismatch)
    {
        var record = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();
        var retained = mismatch is "version" or "current-for-retained";
        var document = new ExportDocumentHandle(record, attachment, 2, "documents/key", new VerifiedDocumentEnvelope(2, "AES-256-GCM", 2, "ref", [], [], 0, null, null, null), retained);
        var decision = new DocumentContentReleaseDecision(true, null, DocumentSecurityLevels.Secured, 1, 1, 1, Guid.CreateVersion7(),
            mismatch == "record" ? Guid.CreateVersion7() : record, mismatch == "attachment" ? Guid.CreateVersion7() : attachment,
            mismatch switch { "version" => 1, "current-for-retained" => null, _ => 2 });
        var opened = 0;
        var source = new VerifiedExportRecordSource(null!, null!, Stubs.Create<IAuthorizationAuthorityClient>((m, _) => throw new NotSupportedException(m.Name)),
            Stubs.Create<IFileStorageProvider>((m, _) => { opened++; throw new NotSupportedException(m.Name); }), null!, null!, new BlDocSec01DocumentSecurityFake());

        var refusal = await Assert.ThrowsAsync<ExportRecordException>(() => source.OpenDocumentAsync(Uploader, document, decision, Stream.Null, Ct));
        Assert.Equal((ExportRecordFailures.AuthorizationChanged, DocumentSecurityErrorCodes.DecisionUnavailable, 0), (refusal.Failure, refusal.DetailCode, opened));
    }

    [Theory]
    [InlineData(2, false, true)]
    [InlineData(null, false, true)]
    [InlineData(2, true, true)]
    [InlineData(null, true, false)]
    [InlineData(3, false, false)]
    public void ADecisionCoversOnlyItsOwnRecordAttachmentAndVersion(int? decidedVersion, bool retained, bool covered)
    {
        var record = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();
        var decision = new DocumentContentReleaseDecision(true, null, DocumentSecurityLevels.Secured, 1, 1, 1, Guid.CreateVersion7(), record, attachment, decidedVersion);
        Assert.Equal(covered, decision.Covers(record, attachment, 2, retained));
        Assert.False(decision.Covers(Guid.CreateVersion7(), attachment, 2, retained));
        Assert.False(decision.Covers(record, Guid.CreateVersion7(), 2, retained));
    }

    // ---- helpers ----

    private const string SecuredOnly = """
        "documentSecurity":{"permittedDocumentSecurityLevels":["Secured"],"minimumDocumentSecurityLevel":"Secured","defaultDocumentSecurityLevel":"Secured"}
        """;

    private const string ProtectedOnly = """
        "documentSecurity":{"permittedDocumentSecurityLevels":["Protected"],"minimumDocumentSecurityLevel":"Protected","defaultDocumentSecurityLevel":"Protected"}
        """;

    private const string BothLevels = """
        "documentSecurity":{"permittedDocumentSecurityLevels":["Secured","Protected"],"minimumDocumentSecurityLevel":"Secured","defaultDocumentSecurityLevel":"Secured"}
        """;

    private static readonly RequestContext Uploader = new(Guid.CreateVersion7(), Guid.CreateVersion7(), "https://issuer.invalid", "subject", "Tester", "assertion", Guid.CreateVersion7());

    private static string WithFilesSettings(string settings) => DraftLayout().Replace("\"label\":\"Files\"", "\"label\":\"Files\"," + settings, StringComparison.Ordinal);

    private static JsonElement Element(string settings) => JsonDocument.Parse("{\"documentSecurity\":" + settings + "}").RootElement.Clone();

    private static RequestContext Owner() => new(Guid.CreateVersion7(), Guid.CreateVersion7(), "https://issuer.invalid", "owner", "Owner", "assertion", Guid.CreateVersion7());

    private static (DocumentSecurityPolicyHandlers Handlers, BlDocSec01DocumentSecurityFake Security, ConcurrentQueue<(SecurityCommandRequest Request, string Key)> Commands) PolicyHandlers(Exception? submitRefusal = null)
    {
        var security = new BlDocSec01DocumentSecurityFake();
        var commands = new ConcurrentQueue<(SecurityCommandRequest, string)>();
        var authority = Stubs.Create<IAuthorizationAuthorityClient>((method, args) =>
        {
            if (method.Name != nameof(IAuthorizationAuthorityClient.SubmitSecurityCommandAsync))
            {
                throw new NotSupportedException(method.Name);
            }

            commands.Enqueue(((SecurityCommandRequest)args[1]!, (string)args[2]!));
            return submitRefusal is { } refusal ? Task.FromException<SecurityCommandResult>(refusal) : Task.FromResult(new SecurityCommandResult(Guid.CreateVersion7(), SecurityCommandStatus.Effective, 13, 13, "Open", null, Guid.Empty));
        });
        return (new DocumentSecurityPolicyHandlers(security, new AuthorityCommandAwaiter(authority, TimeProvider.System)), security, commands);
    }

    private static UploadSessionHandlers Uploads(IBusinessStore store, BlDocSec01DocumentSecurityFake security) =>
        new(store, Stubs.Create<IAuthorizationAuthorityClient>((m, _) => throw new NotSupportedException(m.Name)), Stubs.Create<IFileStorageProvider>((m, _) => m.Name == nameof(IFileStorageProvider.DeleteAsync) ? Task.CompletedTask : throw new NotSupportedException(m.Name)),
            null!, null!, TimeProvider.System, security);

    private static UploadSession Session(bool received) => new()
    {
        UploadSessionId = Guid.CreateVersion7(),
        TenantId = Uploader.OrganizationId,
        FormRecordId = Guid.CreateVersion7(),
        FieldDefinitionId = Guid.CreateVersion7(),
        OwnerUserId = Uploader.LocalUserId,
        SessionIdempotencyKey = "key-0006-abcdef",
        OriginalFileName = "evidence.pdf",
        DeclaredContentType = "application/pdf",
        DeclaredSizeBytes = 10,
        ChunkSizeBytes = 8,
        ExpectedChunkCount = 2,
        ReceivedChunkBitmap = received ? [1, 1] : [1, 0],
        StagingObjectKey = "staging/key",
        SessionState = UploadSessionStates.Open,
        SessionCreatedOn = DateTimeOffset.UtcNow,
        SessionExpiresOn = DateTimeOffset.UtcNow.AddHours(1),
        SessionModifiedOn = DateTimeOffset.UtcNow,
        RequestedDocumentSecurityLevel = DocumentSecurityLevels.Secured,
        AuthorityAllocatedAttachmentId = Guid.CreateVersion7(),
        AuthorityDocumentIntentId = Guid.CreateVersion7(),
    };

    private static IBusinessStore SessionStore(UploadSession session) => Proxy<IBusinessStore>((method, _) => method.Name == nameof(IBusinessStore.BeginScopeAsync)
        ? Task.FromResult(Proxy<IBusinessScope>((scopeMethod, scopeArgs) => scopeMethod.Name switch
        {
            nameof(IBusinessScope.FindUploadSessionAsync) => Task.FromResult<UploadSession?>((Guid)scopeArgs[1]! == session.UploadSessionId ? session : null),
            nameof(IBusinessScope.FindProcessingJobAsync) => Task.FromResult<DocumentProcessingJob?>(null),
            nameof(IBusinessScope.CommitAsync) => Task.CompletedTask,
            nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
            _ => throw new NotSupportedException(scopeMethod.Name),
        }))
        : throw new NotSupportedException(method.Name));

    private static T Proxy<T>(Func<System.Reflection.MethodInfo, object?[], object?> handler)
        where T : class => Stubs.Create<T>(handler);
}
