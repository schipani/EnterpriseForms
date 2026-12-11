using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using EnterpriseForms.Application.Common.Authority;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EnterpriseForms.Infrastructure.Authority;

public sealed class AuthorityClientOptions
{
    public const string SectionName = "TrustAuthority";

    public string? BaseAddress { get; set; }

    /// <summary>Workload credential (issuer/audience/secret) used to mint short-lived HS256 bearer tokens. Secret from deployment configuration only.</summary>
    public string? WorkloadIssuer { get; set; }

    public string? WorkloadAudience { get; set; }

    public string? WorkloadSharedKeyBase64 { get; set; }

    public string WorkloadName { get; set; } = "enterpriseforms-api";

    public int TimeoutSeconds { get; set; } = 10;
}

/// <summary>
/// The only implementation of the authority port. Each call carries a freshly minted workload token (2-minute lifetime)
/// and forwards the end user's assertion unchanged in <c>X-Delegated-User-Assertion</c>; the authority validates both
/// independently. Every non-2xx response maps to <see cref="AuthorityClientException"/>; transport failures map to
/// AUTHORITY_UNAVAILABLE (fail closed). There is no method that can request an arbitrary signature.
/// </summary>
public sealed partial class AuthorityHttpClient(IHttpClientFactory httpClientFactory, IOptions<AuthorityClientOptions> options, TimeProvider clock) : IAuthorizationAuthorityClient, IBrowserSessionStateAuthority, IFieldSearchPolicyAuthority, ISecurityAdministratorAuthority, IOrganizationRosterAuthority, IOwnerRecoveryNoticeAuthority, ITestStackIdentityAuthority, IAuditAccessAuthority, ISecurityCommandTimelineAuthority, ISecurityOverviewAuthority, IIntegrityIncidentAuthority, ISearchIndexAdministrationAuthority, IIndexedSearchAuthority, IIndexedRecordListAuthority, IShareDetailsAuthority, IRecordExportersAuthority, IRecordChallengeAuthority, IDocumentSecurityAuthority
{
    public const string HttpClientName = "trust-authority";

    /// <summary>Phase C15: the header carrying <see cref="DelegatedUserContext.SessionDigestBase64"/> (sent only when present).</summary>
    public const string DelegatedSessionDigestHeader = "X-Delegated-Session-Digest";

    /// <summary>Phase C17: the header carrying <see cref="DelegatedUserContext.GovernanceExportAuthorizationId"/> (sent only when present).</summary>
    public const string GovernanceExportAuthorizationHeader = "X-Governance-Export-Authorization";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly JsonWebTokenHandler tokenHandler = new();

    public Task<PermissionDecision> CheckPermissionAsync(DelegatedUserContext user, PermissionCheckRequest request, CancellationToken cancellationToken) =>
        SendAsync<PermissionDecision>(HttpMethod.Post, "internal/v1/authorization/check", user, request, null, cancellationToken);

    public Task<FormAccessState> GetFormAccessAsync(DelegatedUserContext user, Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken) =>
        SendAsync<FormAccessState>(HttpMethod.Get, $"internal/v1/form-definitions/{organizationId:D}/{formDefinitionId:D}/access", user, null, null, cancellationToken);

    public Task<AuthorityShareDetails> GetShareDetailsAsync(DelegatedUserContext user, Guid organizationId, Guid formRecordId, Guid recordShareId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityShareDetails>(HttpMethod.Get, $"internal/v1/records/{organizationId:D}/{formRecordId:D}/shares/{recordShareId:D}", user, null, null, cancellationToken);

    public Task<AuthorityRecordSecurityHistory> GetRecordSecurityHistoryAsync(DelegatedUserContext user, Guid organizationId, Guid formRecordId, bool ownershipView, CancellationToken cancellationToken) =>
        SendAsync<AuthorityRecordSecurityHistory>(HttpMethod.Get, $"internal/v1/records/{organizationId:D}/{formRecordId:D}/security-history" + (ownershipView ? "?view=ownership" : string.Empty), user, null, null, cancellationToken);

    public Task<AuthorityShareEffectiveScope> GetShareEffectiveScopeAsync(DelegatedUserContext user, Guid organizationId, Guid formRecordId, Guid recordShareId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityShareEffectiveScope>(HttpMethod.Get, $"internal/v1/records/{organizationId:D}/{formRecordId:D}/shares/{recordShareId:D}/effective-scope", user, null, null, cancellationToken);

    public Task<AuthorityMyAccess> GetMyAccessAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityMyAccess>(HttpMethod.Get, $"internal/v1/me/{organizationId:D}/access", user, null, null, cancellationToken);

    public Task<AuthorityMemberOwnedRecords> GetMemberOwnedRecordsAsync(DelegatedUserContext user, Guid organizationId, Guid memberUserId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityMemberOwnedRecords>(HttpMethod.Get, $"internal/v1/members/{organizationId:D}/{memberUserId:D}/owned-records", user, null, null, cancellationToken);

    /// <summary>Any number of checks: split into authority calls of at most 250 and recombined only at one revision (C-27).</summary>
    public Task<IReadOnlyList<PermissionDecision>> CheckPermissionsBatchAsync(DelegatedUserContext user, IReadOnlyList<PermissionCheckRequest> requests, CancellationToken cancellationToken) =>
        PermissionCheckBatching.CheckAllAsync(requests, async (chunk, token) =>
        {
            var response = await SendAsync<BatchResponse>(HttpMethod.Post, "internal/v1/authorization/check-batch", user, new { checks = chunk }, null, token).ConfigureAwait(false);
            return response.Decisions;
        }, cancellationToken);

    public Task<RecordDiscoveryPage> DiscoverAuthorizedRecordsAsync(DelegatedUserContext user, Guid organizationId, int pageSize, string? continuationToken, CancellationToken cancellationToken) =>
        SendAsync<RecordDiscoveryPage>(HttpMethod.Post, "internal/v1/authorization/discover", user, new { organization_id = organizationId, page_size = pageSize, continuation_token = continuationToken }, null, cancellationToken);

    public Task<SecurityCommandResult> SubmitSecurityCommandAsync(DelegatedUserContext user, SecurityCommandRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        SendAsync<SecurityCommandResult>(HttpMethod.Post, "internal/v1/security-commands", user, request, idempotencyKey, cancellationToken);

    public Task<SecurityCommandResult> GetSecurityCommandStatusAsync(DelegatedUserContext user, Guid commandId, CancellationToken cancellationToken) =>
        SendAsync<SecurityCommandResult>(HttpMethod.Get, $"internal/v1/security-commands/{commandId:D}", user, null, null, cancellationToken);

    public Task<PreparedContentOperation> PrepareContentChangeAsync(DelegatedUserContext user, PrepareContentChangeRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        SendAsync<PreparedContentOperation>(HttpMethod.Post, "internal/v1/content-changes/prepare", user, request, idempotencyKey, cancellationToken);

    public Task<AcceptedContentRevision> CommitContentChangeAsync(DelegatedUserContext user, Guid operationId, CommitContentChangeRequest request, CancellationToken cancellationToken) =>
        SendAsync<AcceptedContentRevision>(HttpMethod.Post, $"internal/v1/content-changes/{operationId:D}/commit", user, request, null, cancellationToken);

    public Task<AcceptedContentRevision> GetCommittedContentRevisionAsync(DelegatedUserContext user, Guid organizationId, Guid formRecordId, CancellationToken cancellationToken) =>
        SendAsync<AcceptedContentRevision>(HttpMethod.Get, $"internal/v1/content-revisions/{organizationId:D}/{formRecordId:D}", user, null, null, cancellationToken);

    public Task<VerifyRecordProjectionResult> VerifyRecordProjectionAsync(DelegatedUserContext user, VerifyRecordProjectionRequest request, CancellationToken cancellationToken) =>
        SendAsync<VerifyRecordProjectionResult>(HttpMethod.Post, "internal/v1/integrity/verify-record-projection", user, request, null, cancellationToken);

    public Task<SearchCatalogue> IssueSearchCatalogueAsync(DelegatedUserContext user, SearchCatalogueRequest request, CancellationToken cancellationToken) =>
        SendAsync<SearchCatalogue>(HttpMethod.Post, "internal/v1/search-catalogue", user, request, null, cancellationToken);

    public Task<CatalogueSnapshotValidation> ValidateSearchCatalogueAsync(DelegatedUserContext user, Guid searchCatalogueSnapshotId, CancellationToken cancellationToken) =>
        SendAsync<CatalogueSnapshotValidation>(HttpMethod.Post, $"internal/v1/search-catalogue/{searchCatalogueSnapshotId:D}/validate", user, null, null, cancellationToken);

    public Task<VerifyRecordProjectionsResponse> VerifyRecordProjectionsAsync(DelegatedUserContext user, VerifyRecordProjectionsRequest request, CancellationToken cancellationToken) =>
        SendAsync<VerifyRecordProjectionsResponse>(HttpMethod.Post, "internal/v1/integrity/verify-record-projections", user, request, null, cancellationToken);

    public Task<ContentHistoryPage> GetContentHistoryAsync(DelegatedUserContext user, Guid organizationId, Guid formRecordId, long? afterRevision, int limit, CancellationToken cancellationToken) =>
        SendAsync<ContentHistoryPage>(HttpMethod.Get, $"internal/v1/content-revisions/{organizationId:D}/{formRecordId:D}/history?limit={limit.ToString(System.Globalization.CultureInfo.InvariantCulture)}" + (afterRevision is { } after ? "&after=" + after.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty), user, null, null, cancellationToken);

    public Task<AcceptedContentRevision> GetCommittedContentRevisionForReprotectionAsync(Guid organizationId, Guid formRecordId, Guid reprotectionCommandId, CancellationToken cancellationToken) =>
        SendAsync<AcceptedContentRevision>(HttpMethod.Get, $"internal/v1/content-revisions/{organizationId:D}/{formRecordId:D}?reprotectionCommandId={reprotectionCommandId:D}", null, null, null, cancellationToken);

    public Task<PreparedContentOperation> PrepareReprotectionAsync(PrepareContentChangeRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ReprotectionCommandId is null)
        {
            throw new ArgumentException("a reprotection prepare needs the authorizing command", nameof(request));
        }

        return SendAsync<PreparedContentOperation>(HttpMethod.Post, "internal/v1/content-changes/prepare", null, request, idempotencyKey, cancellationToken);
    }

    public Task<AcceptedContentRevision> CommitReprotectionAsync(Guid operationId, CommitContentChangeRequest request, CancellationToken cancellationToken) =>
        SendAsync<AcceptedContentRevision>(HttpMethod.Post, $"internal/v1/content-changes/{operationId:D}/commit", null, request, null, cancellationToken);

    public Task<AuthorityFieldSearchCapabilities> GetFieldSearchCapabilitiesAsync(DelegatedUserContext user, FieldSearchCapabilitiesQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthorityFieldSearchCapabilities>(HttpMethod.Post, "internal/v1/field-search/capabilities", user, query, null, cancellationToken);

    public Task<AuthoritySearchableForms> GetSearchableFormsAsync(DelegatedUserContext user, SearchableFormsQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthoritySearchableForms>(HttpMethod.Post, "internal/v1/field-search/searchable-forms", user, query, null, cancellationToken);

    public Task<AuthorityAuditAccessDecision> AuthorizeAuditAccessAsync(DelegatedUserContext user, AuditAccessQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthorityAuditAccessDecision>(HttpMethod.Post, "internal/v1/organizations/audit/access", user, query, null, cancellationToken);

    public Task<AuthorityTimelinePage> ReadSecurityCommandTimelineAsync(DelegatedUserContext user, AuthorityTimelineQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthorityTimelinePage>(HttpMethod.Post, "internal/v1/organizations/audit/security-command-timeline", user, query, null, cancellationToken);

    public Task<AuthoritySecurityOverview> ReadSecurityOverviewAsync(DelegatedUserContext user, string section, SecurityOverviewQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthoritySecurityOverview>(HttpMethod.Post, "internal/v1/organizations/security-overview?section=" + Uri.EscapeDataString(section), user, query, null, cancellationToken);

    public Task<AuthoritySecurityCoverage> ReadProtectionCoverageAsync(DelegatedUserContext user, SecurityOverviewQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthoritySecurityCoverage>(HttpMethod.Post, "internal/v1/field-protection/coverage", user, query, null, cancellationToken);

    // Phase C16 (SD-1)
    public Task<AuthorityIntegrityIncidentPage> QueryIntegrityIncidentsAsync(DelegatedUserContext user, IntegrityIncidentQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthorityIntegrityIncidentPage>(HttpMethod.Post, "internal/v1/integrity-incidents/query", user, query, null, cancellationToken);

    public Task<AuthorityIncidentDispositionRecorded> RecordIncidentDispositionAsync(DelegatedUserContext user, IncidentDispositionCommand command, CancellationToken cancellationToken) =>
        SendAsync<AuthorityIncidentDispositionRecorded>(HttpMethod.Post, "internal/v1/integrity-incidents/dispositions", user, command, null, cancellationToken);

    public Task<AuthorityIncidentDispositionHistory> QueryIncidentDispositionsAsync(DelegatedUserContext user, IncidentDispositionQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthorityIncidentDispositionHistory>(HttpMethod.Post, "internal/v1/integrity-incidents/dispositions/query", user, query, null, cancellationToken);

    public Task<AuthoritySecurityAdministratorRoster> GetSecurityAdministratorsAsync(DelegatedUserContext user, SecurityAdministratorRosterQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthoritySecurityAdministratorRoster>(HttpMethod.Post, "internal/v1/security-administrators", user, query, null, cancellationToken);

    public Task<AuthorityOrganizationRoster> GetRosterAsync(DelegatedUserContext user, OrganizationRosterQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthorityOrganizationRoster>(HttpMethod.Post, "internal/v1/organizations/roster", user, query, null, cancellationToken);

    public Task<AuthorityOwnerRecoveryNotice> GetOwnerRecoveryNoticeAsync(DelegatedUserContext user, OwnerRecoveryNoticeQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthorityOwnerRecoveryNotice>(HttpMethod.Post, "internal/v1/organizations/owner-recovery/notice", user, query, null, cancellationToken);

    public Task<AuthorityOwnerRecoveryObjection> ObjectToOwnerRecoveryAsync(DelegatedUserContext user, OwnerRecoveryObjectionCommand command, CancellationToken cancellationToken) =>
        SendAsync<AuthorityOwnerRecoveryObjection>(HttpMethod.Post, "internal/v1/organizations/owner-recovery/objections", user, command, null, cancellationToken);

    public Task<AuthorityFieldSearchAdministration> GetFieldSearchAdministrationAsync(DelegatedUserContext user, FieldSearchAdministrationQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthorityFieldSearchAdministration>(HttpMethod.Post, "internal/v1/field-search/administration", user, query, null, cancellationToken);

    public Task<AuthorityRecordExporters> GetRecordExportersAsync(DelegatedUserContext user, RecordExportersQuery query, CancellationToken cancellationToken) =>
        SendAsync<AuthorityRecordExporters>(HttpMethod.Post, "internal/v1/record-exporters", user, query, null, cancellationToken);

    public Task<AuthoritySearchProjectionRebuild> RebuildSearchProjectionAsync(DelegatedUserContext user, SearchProjectionRebuildCommand command, CancellationToken cancellationToken) =>
        SendAsync<AuthoritySearchProjectionRebuild>(HttpMethod.Post, "internal/v1/search-index/rebuild", user, command, null, cancellationToken);

    public Task<AuthorityIndexedSearchResult> SearchAsync(DelegatedUserContext user, string sessionDigestBase64, string queryNonceBase64, AuthorityIndexedSearchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityIndexedSearchResult>(HttpMethod.Post, "internal/v1/search/indexed-query", user, new IndexedSearchBody(user.OrganizationId, sessionDigestBase64, queryNonceBase64, query), null, cancellationToken);
    }

    public Task<AuthorityIndexedSearchResult> PageAsync(DelegatedUserContext user, Guid searchResultSnapshotId, string sessionDigestBase64, string queryNonceBase64, AuthorityIndexedSearchQuery query, int offset, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<AuthorityIndexedSearchResult>(HttpMethod.Post, $"internal/v1/search/indexed-query/{searchResultSnapshotId:D}/page", user, new IndexedSearchPageBody(user.OrganizationId, sessionDigestBase64, queryNonceBase64, query, offset), null, cancellationToken);
    }

    public Task<AuthorityIndexedRecordListResult> ListRecordsAsync(DelegatedUserContext user, AuthorityIndexedRecordListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(query);
        return SendAsync<AuthorityIndexedRecordListResult>(HttpMethod.Post, "internal/v1/search/indexed-records", user,
            new IndexedRecordListBody(user.OrganizationId, query.FormDefinitionId, query.RecordStatus, query.IncludeChildren, query.IncludeArchived, query.SortBy, query.SortDirection, query.Offset, query.PageSize,
                query.ExpectedAuthorizationRevision), null, cancellationToken);
    }

    public Task RecordSearchExecutionAsync(DelegatedUserContext user, Guid searchCatalogueSnapshotId, SearchExecutionEvidence evidence, CancellationToken cancellationToken) =>
        SendAsync<System.Text.Json.JsonElement>(HttpMethod.Post, $"internal/v1/search-catalogue/{searchCatalogueSnapshotId:D}/executions", user, evidence, null, cancellationToken);

    public Task<AuthorityStackIdentity> GetTestStackIdentityAsync(CancellationToken cancellationToken) =>
        SendAsync<AuthorityStackIdentity>(HttpMethod.Get, "internal/v1/testing/stack-identity", null, null, null, cancellationToken);

    public Task<BrowserSessionState> CreateSessionAsync(DelegatedUserContext user, string sessionDigestBase64, DateTimeOffset absoluteExpiresOn, string? replacedSessionDigestBase64, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<BrowserSessionState>(HttpMethod.Post, "internal/v1/sessions", user, new SessionCreateBody(user.OrganizationId, sessionDigestBase64, absoluteExpiresOn, replacedSessionDigestBase64), null, cancellationToken);
    }

    public Task<BrowserSessionState> ValidateSessionAsync(DelegatedUserContext user, string sessionDigestBase64, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<BrowserSessionState>(HttpMethod.Post, "internal/v1/sessions/validate", user, new SessionDigestBody(user.OrganizationId, sessionDigestBase64), null, cancellationToken);
    }

    public Task<BrowserSessionState> RevokeSessionAsync(DelegatedUserContext user, string sessionDigestBase64, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<BrowserSessionState>(HttpMethod.Post, "internal/v1/sessions/revoke", user, new SessionDigestBody(user.OrganizationId, sessionDigestBase64), null, cancellationToken);
    }

    /// <summary>user == null: workload-only call (reprotection); the authority then requires the operation's own authorization reference.</summary>
    private async Task<T> SendAsync<T>(HttpMethod method, string path, DelegatedUserContext? user, object? body, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.BaseAddress) || string.IsNullOrWhiteSpace(settings.WorkloadSharedKeyBase64))
        {
            throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "authority not configured");
        }

        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", MintWorkloadToken(settings));
        if (user is not null)
        {
            request.Headers.Add("X-Delegated-User-Assertion", user.RawAssertion);
            if (!string.IsNullOrEmpty(user.SessionDigestBase64))
            {
                // Phase C15: the browser session the caller acts in (digest only); the Authority binds and checks record unlocks against it.
                request.Headers.Add(DelegatedSessionDigestHeader, user.SessionDigestBase64);
            }

            if (user.GovernanceExportAuthorizationId is { } governance)
            {
                // Phase C17: the governance export this content read serves (the Authority decides what it confers).
                request.Headers.Add(GovernanceExportAuthorizationHeader, governance.ToString("D"));
            }
        }

        request.Headers.Add("X-Correlation-Id", Guid.CreateVersion7().ToString("D"));
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        EnvelopeCapability.Declare(request); // E3-M2f-1: every request of this build declares its fixed capability (CAP-S2)
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Json);
        }

        HttpResponseMessage response;
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            client.BaseAddress = new Uri(settings.BaseAddress, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(Math.Max(1, settings.TimeoutSeconds));
            response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "authority unreachable: " + ex.Message);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "authority timeout: " + ex.Message);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                var payload = await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false);
                return payload ?? throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "empty authority response");
            }

            ErrorBody? error = null;
            try
            {
                error = await response.Content.ReadFromJsonAsync<ErrorBody>(Json, cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException)
            {
            }

            var status = (int)response.StatusCode;
            var code = error?.ErrorCode ?? (response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "UNAUTHORIZED",
                HttpStatusCode.Forbidden => "FORBIDDEN",
                HttpStatusCode.NotFound => "NOT_FOUND",
                _ => "AUTHORITY_ERROR",
            });
            throw new AuthorityClientException(code, status is 401 or 403 or 404 or 409 or 422 or 423 or 429 || IsDocumentPinRefusal(status, code) ? status : 503, error?.Retryable ?? status >= 500, error?.Detail)
            {
                ConditionNumber = error?.ConditionNumber,
                LimitKind = error?.LimitKind,
                OwnedRecordCount = error?.OwnedRecordCount,
                NotReadyReason = error?.NotReadyReason,
                LockedOutUntil = LockedOutUntilOf(response, error),
            };
        }
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2b: the Authority answers a PIN that breaks the rules (and a missing PIN or an invalid unlock lifetime) with 400 and a
    /// specific <c>DOCUMENT_PIN_*</c> / <c>DOCUMENT_UNLOCK_LIFETIME_INVALID</c> code. Any other 400 stays an outage-class 503 (fail closed);
    /// only these named, PIN-free refusals pass through, so a person can correct the PIN instead of seeing "Authority unavailable".
    /// </summary>
    internal static bool IsDocumentPinRefusal(int status, string code) =>
        status == 400 && (code.StartsWith("DOCUMENT_PIN_", StringComparison.Ordinal) || string.Equals(code, "DOCUMENT_UNLOCK_LIFETIME_INVALID", StringComparison.Ordinal));

    /// <summary>Phase C15: the Authority's <c>locked_out_until</c>, else its <c>Retry-After</c> (seconds or date) from now; null when it gave neither.</summary>
    private DateTimeOffset? LockedOutUntilOf(HttpResponseMessage response, ErrorBody? error)
    {
        if (error?.LockedOutUntil is { } until)
        {
            return until.ToUniversalTime();
        }

        var header = response.Headers.RetryAfter;
        return header?.Delta is { } delta ? clock.GetUtcNow() + (delta < TimeSpan.Zero ? TimeSpan.Zero : delta) : header?.Date?.ToUniversalTime();
    }

    private string MintWorkloadToken(AuthorityClientOptions settings)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var key = new SymmetricSecurityKey(Convert.FromBase64String(settings.WorkloadSharedKeyBase64!));
        return tokenHandler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = settings.WorkloadIssuer,
            Audience = settings.WorkloadAudience,
            IssuedAt = now,
            NotBefore = now.AddSeconds(-5),
            Expires = now.AddMinutes(2),
            Claims = new Dictionary<string, object> { ["workload_role"] = "business-api", ["workload_name"] = settings.WorkloadName },
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        });
    }

    private sealed record BatchResponse(IReadOnlyList<PermissionDecision> Decisions);

    private sealed record SessionCreateBody(Guid OrganizationId, string SessionDigestBase64, DateTimeOffset AbsoluteExpiresOn, string? ReplacedSessionDigestBase64);

    private sealed record SessionDigestBody(Guid OrganizationId, string SessionDigestBase64);

    private sealed record IndexedSearchBody(Guid OrganizationId, string SessionDigestBase64, string QueryNonceBase64, AuthorityIndexedSearchQuery Query);

    private sealed record IndexedRecordListBody(Guid OrganizationId, Guid? FormDefinitionId, string? RecordStatus, bool IncludeChildren, bool IncludeArchived, string? SortBy, string SortDirection, int Offset, int PageSize,
        long? ExpectedAuthorizationRevision);

    private sealed record IndexedSearchPageBody(Guid OrganizationId, string SessionDigestBase64, string QueryNonceBase64, AuthorityIndexedSearchQuery Query, int Offset);

    private sealed record ErrorBody(string? ErrorCode, Guid? CorrelationId, bool? Retryable, string? Detail, int? ConditionNumber = null, string? LimitKind = null, int? OwnedRecordCount = null, string? NotReadyReason = null, DateTimeOffset? LockedOutUntil = null);
}
