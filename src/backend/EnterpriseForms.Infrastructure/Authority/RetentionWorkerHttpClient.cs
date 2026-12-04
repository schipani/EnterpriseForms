using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>
/// Phase C16 (C16-AIR-01): the retention worker credential. Configured for the Worker only (section <c>RetentionWorker</c>); complete or
/// absent, with an issuer and key distinct from the business workload credential. Without it every disposition fails closed.
/// </summary>
public sealed class RetentionWorkerOptions
{
    public const string SectionName = "RetentionWorker";

    public string? Issuer { get; set; }

    public string? Audience { get; set; }

    public string? SharedKeyBase64 { get; set; }

    public string WorkloadName { get; set; } = "business-retention-worker";

    public int TimeoutSeconds { get; set; } = 30;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Issuer) && !string.IsNullOrWhiteSpace(Audience) && KeyLength >= 32;

    public bool IsPartlyConfigured => !IsConfigured && (!string.IsNullOrWhiteSpace(Issuer) || !string.IsNullOrWhiteSpace(Audience) || !string.IsNullOrWhiteSpace(SharedKeyBase64));

    private int KeyLength
    {
        get
        {
            try
            {
                return string.IsNullOrWhiteSpace(SharedKeyBase64) ? 0 : Convert.FromBase64String(SharedKeyBase64).Length;
            }
            catch (FormatException)
            {
                return 0;
            }
        }
    }
}

/// <summary>
/// The only implementation of <see cref="IRetentionWorkerAuthority"/>: mints short-lived tokens with <c>workload_role =
/// business-retention-worker</c> and calls the Authority's disposition routes. No user assertion exists here. Errors map to
/// <see cref="AuthorityClientException"/> with the Authority's code.
/// </summary>
public sealed class RetentionWorkerHttpClient(IHttpClientFactory httpClientFactory, IOptions<RetentionWorkerOptions> options, IOptions<AuthorityClientOptions> authority, TimeProvider clock)
    : IRetentionWorkerAuthority, IOffboardingDispositionAuthority
{
    public const string HttpClientName = "trust-authority-retention-worker";
    private const string RetentionPath = "internal/v1/retention-purge-authorizations";
    private const string OffboardingDispositionPath = "internal/v1/organization-offboarding/dispositions";

    // C17 fix: the offboarding disposition queue and report use this (retention worker) credential only.
    public Task<AuthorityOffboardingDispositionPending> GetPendingOffboardingDispositionsAsync(OffboardingDispositionPendingLookup lookup, CancellationToken cancellationToken) =>
        SendAsync<AuthorityOffboardingDispositionPending>(HttpMethod.Post, OffboardingDispositionPath + "/pending", lookup, cancellationToken);

    public Task<AuthorityOffboardingDispositionReportResult> ReportOffboardingDispositionAsync(Guid caseId, OffboardingDispositionReportCommand command, CancellationToken cancellationToken) =>
        SendAsync<AuthorityOffboardingDispositionReportResult>(HttpMethod.Post, $"{OffboardingDispositionPath}/{caseId:D}/report", command, cancellationToken);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = null,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly JsonWebTokenHandler tokenHandler = new();

    public Task<AuthorityRetentionPurgeAuthorization> GetRetentionPurgeAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityRetentionPurgeAuthorization>(HttpMethod.Get, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}?organization_id={organizationId:D}", null, cancellationToken);

    public Task<IReadOnlyList<AuthorityRetentionLegalHold>> GetActiveLegalHoldsAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, CancellationToken cancellationToken) =>
        SendAsync<IReadOnlyList<AuthorityRetentionLegalHold>>(HttpMethod.Get, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}/active-legal-holds?organization_id={organizationId:D}", null, cancellationToken);

    public Task<AuthorityPurgeRecordResult> PurgeRecordContentAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, string categoryName, Guid expectedCommittedOperationId,
        IReadOnlyList<StagedContentItem> observedItems, IReadOnlyList<string> attachmentVersionRowsBase64, CancellationToken cancellationToken) =>
        SendAsync<AuthorityPurgeRecordResult>(HttpMethod.Post, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}/purge-record", new
        {
            organization_id = organizationId,
            form_record_id = formRecordId,
            category_name = categoryName,
            expected_committed_operation_id = expectedCommittedOperationId,
            observed_items = observedItems,
            attachment_version_rows_base64 = attachmentVersionRowsBase64,
        }, cancellationToken);

    public Task<AuthorityDisposeFieldHistoryResult> DisposeFieldHistoryAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, Guid fieldDefinitionId, CancellationToken cancellationToken) =>
        SendAsync<AuthorityDisposeFieldHistoryResult>(HttpMethod.Post, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}/dispose-field-history",
            new { organization_id = organizationId, form_record_id = formRecordId, field_definition_id = fieldDefinitionId }, cancellationToken);

    public Task<AuthorityDisposeAttachmentVersionResult> DisposeAttachmentVersionAsync(Guid organizationId, Guid retentionPurgeAuthorizationId, Guid formRecordId, Guid fileAttachmentId, int attachmentVersionNumber,
        string attachmentVersionRowBase64, CancellationToken cancellationToken) =>
        SendAsync<AuthorityDisposeAttachmentVersionResult>(HttpMethod.Post, $"{RetentionPath}/{retentionPurgeAuthorizationId:D}/dispose-attachment-version",
            new
            {
                organization_id = organizationId, form_record_id = formRecordId, file_attachment_id = fileAttachmentId, attachment_version_number = attachmentVersionNumber,
                attachment_version_canonical_bytes_base64 = attachmentVersionRowBase64,
            }, cancellationToken);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.IsConfigured || string.IsNullOrWhiteSpace(authority.Value.BaseAddress))
        {
            throw new AuthorityClientException("RETENTION_WORKER_NOT_CONFIGURED", 503, false, "the retention worker credential is not configured");
        }

        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", MintToken(settings));
        request.Headers.Add("X-Correlation-Id", Guid.CreateVersion7().ToString("D"));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Json);
        }

        HttpResponseMessage response;
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            client.BaseAddress = new Uri(authority.Value.BaseAddress!, UriKind.Absolute);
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
                return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false)
                       ?? throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "empty authority response");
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
            throw new AuthorityClientException(code, status is 401 or 403 or 404 or 409 or 410 or 422 or 423 or 429 ? status : 503, error?.Retryable ?? status >= 500, error?.Detail);
        }
    }

    private string MintToken(RetentionWorkerOptions settings)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return tokenHandler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = settings.Issuer,
            Audience = settings.Audience,
            IssuedAt = now,
            NotBefore = now.AddSeconds(-5),
            Expires = now.AddMinutes(2),
            Claims = new Dictionary<string, object> { ["workload_role"] = "business-retention-worker", ["workload_name"] = settings.WorkloadName },
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(settings.SharedKeyBase64!)), SecurityAlgorithms.HmacSha256),
        });
    }

    private sealed record ErrorBody(string? ErrorCode, bool? Retryable, string? Detail);
}
