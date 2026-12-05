using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Documents.Documents;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Application.Features.Sharing.RecordSecurity;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Infrastructure.Authority;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C15 (CLAUDE.md §4C.5/§4C.8, SEC-16): the business side of record access challenges. The four <c>/api/v1</c> routes through the
/// real pipeline (session cookie, CSRF, Idempotency-Key, no-store, Problem Details of the Authority's refusals incl. 429 Retry-After, the
/// concealing 404) with the Authority and business store as stubs; the passphrase is forwarded once and never echoed, logged or audited.
/// The wire of the Authority adapter (the <c>X-Delegated-Session-Digest</c> header, routes, snake_case bodies, Retry-After). The single
/// mapping of the Authority's <c>RECORD_CHALLENGE_REQUIRED</c> denial to 403 on the record read and document download paths.
/// </summary>
public sealed class C15RecordChallengeContractTests : IDisposable
{
    private const string Secret = "correct horse battery staple c15";
    private const string WorkloadKey = "d29ya2xvYWQtZGV2LW9ubHktc2hhcmVkLWtleS0wMDAwMDAwMDAwMA==";
    private static readonly Guid Record = Guid.CreateVersion7();

    private readonly CapturingLoggerProvider logs = new();
    private readonly FakeSessionStateAuthority sessions = new();
    private readonly FakeChallengeAuthority authority = new();
    private readonly AuditCapture audit = new();
    private readonly WebApplicationFactory<Program> api;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public C15RecordChallengeContractTests()
    {
        api = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("ConnectionStrings:BusinessDb", "Host=127.0.0.1;Port=9;Database=none;Username=none;Password=none;Timeout=2");
            b.UseSetting("TrustAuthority:BaseAddress", "http://127.0.0.1:9");
            b.ConfigureLogging(l => l.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton<IBrowserSessionStateAuthority>(sessions);
                s.RemoveAll<RecordSecurityHandlers>();
                s.AddSingleton(new RecordSecurityHandlers(authority, audit.Store, TimeProvider.System));
                s.RemoveAll<RecordSecurityPolicyHandlers>();
                s.AddSingleton(new RecordSecurityPolicyHandlers(authority, audit.Store, TimeProvider.System));
            });
        });
    }

    public void Dispose() => api.Dispose();

    // ---- the four public routes ----

    [Fact]
    public async Task TheStateIsTheAuthoritysNoStoreAndTheSessionDigestReachesTheAuthority()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        authority.State = State(enabled: true, unlockExpiresOn: DateTimeOffset.UnixEpoch.AddDays(1));

        var response = await SendAsync("GET", $"/api/v1/form-records/{Record:D}/security", session);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(body.GetProperty("isChallengeEnabled").GetBoolean());
        Assert.Equal("Passphrase", body.GetProperty("challengeTypeName").GetString());
        Assert.Equal(4, body.GetProperty("challengePolicyVersion").GetInt64());
        Assert.Equal(15, body.GetProperty("unlockLifetimeMinutes").GetInt32());
        Assert.True(body.GetProperty("canManageChallenge").GetBoolean());
        Assert.Equal(DateTimeOffset.UnixEpoch.AddDays(1), body.GetProperty("callerUnlockExpiresOn").GetDateTimeOffset());
        Assert.Equal(session.Digest, Assert.Single(authority.Users).SessionDigestBase64);

        using var anonymous = api.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/form-records/{Record:D}/security", Ct)).StatusCode);
    }

    [Fact]
    public async Task AnUndiscoverableRecordIsTheConcealing404()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        authority.Refusal = new AuthorityClientException("NOT_FOUND", 404, false);

        var response = await SendAsync("GET", $"/api/v1/form-records/{Record:D}/security", session);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("RECORD_NOT_FOUND", await TitleAsync(response));
    }

    [Fact]
    public async Task ConfigureNeedsAnIdempotencyKeyAndNothingReachesTheAuthorityWithoutOne()
    {
        var session = SessionTestSupport.Issue(api, sessions);

        var response = await SendAsync("PUT", $"/api/v1/form-records/{Record:D}/security/challenge", session, new { challengeAction = "Enable", challengeSecret = Secret });

        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Equal("IDEMPOTENCY_KEY_REQUIRED", await TitleAsync(response));
        Assert.Empty(authority.Configured);
        await AssertSecretNowhereAsync(response);
    }

    [Fact]
    public async Task EnablingForwardsThePassphraseOnceWithTheStepUpMarkerAndNeverEchoesLogsOrAuditsIt()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        authority.State = State(enabled: true);

        var response = await SendAsync("PUT", $"/api/v1/form-records/{Record:D}/security/challenge", session,
            new { challengeAction = "Enable", challengeSecret = Secret, unlockLifetimeMinutes = 15, useDevelopmentStepUp = true }, idempotencyKey: "c15-enable-0001");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var (command, key) = Assert.Single(authority.Configured);
        Assert.Equal(("Enable", Secret, 15, "synthetic-development-step-up"), (command.ChallengeAction, command.ChallengeSecret, command.UnlockLifetimeMinutes, command.StepUpEvidence));
        Assert.Equal("record-challenge:c15-enable-0001", key);
        Assert.Equal(session.Digest, authority.Users.Single().SessionDigestBase64);
        Assert.DoesNotContain(Secret, command.ToString(), StringComparison.Ordinal);
        var recorded = Assert.Single(audit.Events);
        Assert.Equal((AuditActions.RecordChallengeEnabled, "Success", Record), (recorded.EventAction, recorded.EventOutcome, recorded.FormRecordId!.Value));
        Assert.Equal(AuditEventCatalog.Entries[AuditActions.RecordChallengeEnabled].Shown.Select(r => r.Key).Order(StringComparer.Ordinal), JsonDocument.Parse(recorded.EventMetadataJson).RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        await AssertSecretNowhereAsync(response);
    }

    public static TheoryData<string, int> ConfigureRefusals => new()
    {
        { "RECORD_CHALLENGE_SECRET_INVALID", 422 },
        { "RECORD_CHALLENGE_VERSION_CONFLICT", 409 },
        { "STEP_UP_REQUIRED", 403 },
        { "RECORD_CHALLENGE_FAILED", 403 },
    };

    [Theory]
    [MemberData(nameof(ConfigureRefusals))]
    public async Task TheAuthoritysConfigureRefusalsPassThroughAsProblemDetailsWithoutTheSecret(string code, int status)
    {
        var session = SessionTestSupport.Issue(api, sessions);
        authority.Refusal = new AuthorityClientException(code, status, false, "refused");

        var response = await SendAsync("PUT", $"/api/v1/form-records/{Record:D}/security/challenge", session,
            new { challengeAction = "Rotate", challengeSecret = Secret, expectedChallengePolicyVersion = 3 }, idempotencyKey: "c15-rotate-0001");

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(code, await TitleAsync(response));
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Empty(audit.Events); // nothing changed, nothing recorded as changed
        await AssertSecretNowhereAsync(response);
    }

    [Fact]
    public async Task AShapeErrorIsRefusedBeforeTheAuthority()
    {
        var session = SessionTestSupport.Issue(api, sessions);

        var unknown = await SendAsync("PUT", $"/api/v1/form-records/{Record:D}/security/challenge", session, new { challengeAction = "Weaken", challengeSecret = Secret }, idempotencyKey: "c15-shape-0001");
        var disableWithSecret = await SendAsync("PUT", $"/api/v1/form-records/{Record:D}/security/challenge", session, new { challengeAction = "Disable", challengeSecret = Secret }, idempotencyKey: "c15-shape-0002");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, disableWithSecret.StatusCode);
        Assert.Empty(authority.Configured);
        await AssertSecretNowhereAsync(unknown);
    }

    [Fact]
    public async Task AWrongPassphraseIsTheGeneric403AndIsAuditedAsDeniedWithoutTheSecret()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        authority.Refusal = new AuthorityClientException("RECORD_CHALLENGE_FAILED", 403, false, "the record could not be unlocked");

        var response = await SendAsync("POST", $"/api/v1/form-records/{Record:D}/challenge/verify", session, new { challengeSecret = Secret });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("RECORD_CHALLENGE_FAILED", await TitleAsync(response));
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Equal(Secret, Assert.Single(authority.Verified).ChallengeSecret);
        var recorded = Assert.Single(audit.Events);
        Assert.Equal((AuditActions.RecordUnlockFailed, "Denied"), (recorded.EventAction, recorded.EventOutcome));
        Assert.Contains("RECORD_CHALLENGE_FAILED", recorded.EventMetadataJson, StringComparison.Ordinal);
        await AssertSecretNowhereAsync(response);
    }

    [Fact]
    public async Task ALockoutIs429WithRetryAfterAndTheLockoutEndAsAReasonParameter()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        var before = DateTimeOffset.UtcNow;
        var until = before.AddSeconds(119.2);
        authority.Refusal = new AuthorityClientException("RECORD_CHALLENGE_LOCKED", 429, false, "locked") { LockedOutUntil = until };

        var response = await SendAsync("POST", $"/api/v1/form-records/{Record:D}/challenge/verify", session, new { challengeSecret = Secret });

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("RECORD_CHALLENGE_LOCKED", await TitleAsync(response));
        // Retry-After is the whole seconds left until the lockout ends, measured against the clock while the request ran (the contract
        // project runs in parallel, so the request itself can take several seconds).
        var after = DateTimeOffset.UtcNow;
        Assert.InRange(response.Headers.RetryAfter!.Delta!.Value, until - after - TimeSpan.FromSeconds(1), until - before + TimeSpan.FromSeconds(1));
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal("RECORD_CHALLENGE_LOCKED_UNTIL", problem.GetProperty("reason").GetString());
        Assert.Equal(until.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'Z'", System.Globalization.CultureInfo.InvariantCulture), problem.GetProperty("reason_parameters").GetProperty("lockedOutUntil").GetString());
        Assert.Equal(AuditActions.RecordUnlockFailed, Assert.Single(audit.Events).EventAction);
        await AssertSecretNowhereAsync(response);
    }

    [Fact]
    public async Task ASuccessfulUnlockReturnsOnlyItsExpiry()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        var expires = new DateTimeOffset(2026, 12, 3, 12, 15, 0, TimeSpan.Zero);
        authority.Unlock = new RecordUnlockResult(expires);

        var response = await SendAsync("POST", $"/api/v1/form-records/{Record:D}/challenge/verify", session, new { challengeSecret = Secret });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(["unlockExpiresOn"], body.EnumerateObject().Select(p => p.Name));
        Assert.Equal(expires, body.GetProperty("unlockExpiresOn").GetDateTimeOffset());
        Assert.Equal(session.Digest, authority.Users.Single().SessionDigestBase64);
        Assert.Equal(AuditActions.RecordUnlockSucceeded, Assert.Single(audit.Events).EventAction);
        await AssertSecretNowhereAsync(response);
    }

    [Fact]
    public async Task RevokingUnlocksForwardsTheStepUpChoiceAndIsAudited()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        authority.State = State(enabled: true);

        var response = await SendAsync("POST", $"/api/v1/form-records/{Record:D}/challenge/revoke-unlocks", session, new { useDevelopmentStepUp = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Equal("synthetic-development-step-up", Assert.Single(authority.Revoked).StepUpEvidence);
        Assert.Equal(AuditActions.RecordUnlocksRevoked, Assert.Single(audit.Events).EventAction);
    }

    public static TheoryData<string, string> UnsafeRoutes => new()
    {
        { "PUT", $"/api/v1/form-records/{Record:D}/security/challenge" },
        { "POST", $"/api/v1/form-records/{Record:D}/challenge/verify" },
        { "POST", $"/api/v1/form-records/{Record:D}/challenge/revoke-unlocks" },
    };

    [Theory]
    [MemberData(nameof(UnsafeRoutes))]
    public async Task ACookieSessionCommandWithoutTheCsrfTokenIsRejectedBeforeTheAuthority(string method, string path)
    {
        var session = SessionTestSupport.Issue(api, sessions);

        var response = await SendAsync(method, path, session, new { challengeAction = "Enable", challengeSecret = Secret }, idempotencyKey: "c15-csrf-0001", csrf: false);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("CSRF_TOKEN_INVALID", await TitleAsync(response));
        Assert.Empty(authority.Users);
        await AssertSecretNowhereAsync(response);
    }

    // ---- the Authority adapter's wire ----

    [Fact]
    public async Task TheSessionDigestHeaderIsSentWhenTheContextHasOneAndOmittedOtherwise()
    {
        var wire = new Wire(200, JsonSerializer.Serialize(new { allowed = true, denial_reason_code = (string?)null, authorization_revision = 3, projection_revision = 3, content_revision = (long?)null, correlation_id = Guid.CreateVersion7() }));
        var client = Client(wire);
        var request = new PermissionCheckRequest(Guid.CreateVersion7(), new ResourceReference(ProtectedResourceKind.FormRecord, Record), ProtectedAction.Read);

        await client.CheckPermissionAsync(User("c2Vzc2lvbi1kaWdlc3Q="), request, Ct);
        await client.CheckPermissionAsync(User(null), request, Ct);
        await client.CheckPermissionAsync(Context(null).ToDelegatedUser(), request, Ct);
        await client.CheckPermissionAsync(Context("ZnJvbS1jb250ZXh0").ToDelegatedUser(), request, Ct);

        Assert.Equal(["c2Vzc2lvbi1kaWdlc3Q=", null, null, "ZnJvbS1jb250ZXh0"], wire.Requests.Select(r => r.Headers.GetValueOrDefault(AuthorityHttpClient.DelegatedSessionDigestHeader)));
    }

    [Fact]
    public async Task TheChallengeRoutesUseTheFixedPathsSnakeCaseBodiesAndTheIdempotencyKeyOnlyOnConfigure()
    {
        var organization = Guid.CreateVersion7();
        var state = JsonSerializer.Serialize(new { organization_id = organization, form_record_id = Record, is_challenge_enabled = true, challenge_type_name = "Passphrase", challenge_policy_version = 2, unlock_lifetime_minutes = 5, can_manage_challenge = true, caller_locked_out_until = "2026-12-03T10:00:00Z" });
        var wire = new Wire(200, state);
        var client = Client(wire);
        var user = User("ZGlnZXN0");

        var read = await client.GetRecordChallengeStateAsync(user, organization, Record, Ct);
        await client.ConfigureRecordChallengeAsync(user, Record, new ConfigureRecordChallengeCommand(organization, "Enable", Secret, 5, null, "synthetic-development-step-up"), "record-challenge:key-0001", Ct);
        await client.ConfigureRecordChallengeAsync(user, Record, new ConfigureRecordChallengeCommand(organization, "Disable"), "record-challenge:key-0002", Ct);
        wire.Body = JsonSerializer.Serialize(new { unlock_expires_on = "2026-12-03T10:15:00Z" });
        var unlock = await client.VerifyRecordChallengeAsync(user, Record, new VerifyRecordChallengeCommand(organization, Secret), Ct);
        wire.Body = state;
        await client.RevokeRecordUnlocksAsync(user, Record, new RevokeRecordUnlocksCommand(organization), Ct);

        Assert.Equal((true, 2L, 5, new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero)), (read.IsChallengeEnabled, read.ChallengePolicyVersion, read.UnlockLifetimeMinutes!.Value, read.CallerLockedOutUntil!.Value));
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero), unlock.UnlockExpiresOn);
        var root = $"/internal/v1/records/{Record:D}/challenge";
        Assert.Equal(
            [("GET", root + $"?organization_id={organization:D}"), ("POST", root + "/configure"), ("POST", root + "/configure"), ("POST", root + "/verify"), ("POST", root + "/revoke-unlocks")],
            wire.Requests.Select(r => (r.Method, r.PathAndQuery)));
        Assert.Equal(["record-challenge:key-0001", "record-challenge:key-0002"], wire.Requests.Where(r => r.Headers.ContainsKey("Idempotency-Key")).Select(r => r.Headers["Idempotency-Key"]));
        Assert.All(wire.Requests, r => Assert.Equal("ZGlnZXN0", r.Headers[AuthorityHttpClient.DelegatedSessionDigestHeader]));

        using var enable = JsonDocument.Parse(wire.Requests[1].Body!);
        Assert.Equal(["challenge_action", "challenge_secret", "organization_id", "step_up_evidence", "unlock_lifetime_minutes"], enable.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Secret, enable.RootElement.GetProperty("challenge_secret").GetString());
        using var disable = JsonDocument.Parse(wire.Requests[2].Body!);
        Assert.Equal(["challenge_action", "organization_id"], disable.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        using var verify = JsonDocument.Parse(wire.Requests[3].Body!);
        Assert.Equal(["challenge_secret", "organization_id"], verify.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Secret, new VerifyRecordChallengeCommand(organization, Secret).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, new EnterpriseForms.Contracts.Features.VerifyRecordChallengeRequest(Secret).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, new EnterpriseForms.Contracts.Features.ConfigureRecordChallengeRequest("Enable", Secret).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheAncestorProtectionFlagCrossesTheAdapterAndThePublicRoute()
    {
        // C15 review (ancestor unlock): the Authority's is_protected_by_ancestor (absent: false) reaches the public isProtectedByAncestor.
        var organization = Guid.CreateVersion7();
        var wire = new Wire(200, JsonSerializer.Serialize(new { organization_id = organization, form_record_id = Record, is_challenge_enabled = false, challenge_type_name = "Passphrase", challenge_policy_version = 0, unlock_lifetime_minutes = 15, can_manage_challenge = true, is_protected_by_ancestor = true }));
        Assert.True((await Client(wire).GetRecordChallengeStateAsync(User("ZGlnZXN0"), organization, Record, Ct)).IsProtectedByAncestor);
        wire.Body = JsonSerializer.Serialize(new { organization_id = organization, form_record_id = Record, is_challenge_enabled = true, challenge_type_name = "Passphrase", challenge_policy_version = 1, unlock_lifetime_minutes = 15, can_manage_challenge = true });
        Assert.False((await Client(wire).GetRecordChallengeStateAsync(User("ZGlnZXN0"), organization, Record, Ct)).IsProtectedByAncestor);

        var session = SessionTestSupport.Issue(api, sessions);
        authority.State = State(enabled: false) with { IsProtectedByAncestor = true };
        var response = await SendAsync("GET", $"/api/v1/form-records/{Record:D}/security", session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((false, true), (body.GetProperty("isChallengeEnabled").GetBoolean(), body.GetProperty("isProtectedByAncestor").GetBoolean()));
        // A boolean only: no ancestor identity is ever part of the response.
        // Phase C15 outstanding adds the effective policy, the setup flag and the (manager-only) recovery summary: still no ancestor identity.
        Assert.Equal(["callerLockedOutUntil", "callerOwnUnlockExpiresOn", "callerUnlockExpiresOn", "canManageChallenge", "challengePolicyVersion", "challengeTypeName", "effectiveChallengeRequirement", "effectiveDiscoveryMode", "formRecordId",
                "isChallengeEnabled", "isProtectedByAncestor", "isSetupRequired", "organizationId", "recoveryRequest", "unlockLifetimeMinutes"],
            body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ALockoutRefusalCarriesTheAuthoritysRetryTime()
    {
        var body = JsonSerializer.Serialize(new { error_code = "RECORD_CHALLENGE_LOCKED", correlation_id = Guid.CreateVersion7(), retryable = false, detail = "locked" });
        var withHeader = new Wire(429, body) { RetryAfterSeconds = 120 };
        var before = DateTimeOffset.UtcNow;
        var locked = await Assert.ThrowsAsync<AuthorityClientException>(() => Client(withHeader).VerifyRecordChallengeAsync(User(null), Record, new VerifyRecordChallengeCommand(Guid.CreateVersion7(), Secret), Ct));
        Assert.Equal(("RECORD_CHALLENGE_LOCKED", 429), (locked.ErrorCode, locked.HttpStatusCode));
        Assert.InRange(locked.LockedOutUntil!.Value, before.AddSeconds(120), DateTimeOffset.UtcNow.AddSeconds(120));

        var until = DateTimeOffset.UtcNow.AddMinutes(10);
        var withBody = new Wire(429, JsonSerializer.Serialize(new { error_code = "RECORD_CHALLENGE_LOCKED", correlation_id = Guid.CreateVersion7(), retryable = false, locked_out_until = until }));
        var fromBody = await Assert.ThrowsAsync<AuthorityClientException>(() => Client(withBody).VerifyRecordChallengeAsync(User(null), Record, new VerifyRecordChallengeCommand(Guid.CreateVersion7(), Secret), Ct));
        Assert.Equal(until.ToUniversalTime(), fromBody.LockedOutUntil!.Value);

        var without = await Assert.ThrowsAsync<AuthorityClientException>(() => Client(new Wire(403, JsonSerializer.Serialize(new { error_code = "RECORD_CHALLENGE_FAILED", correlation_id = Guid.CreateVersion7(), retryable = false }))).VerifyRecordChallengeAsync(User(null), Record, new VerifyRecordChallengeCommand(Guid.CreateVersion7(), Secret), Ct));
        Assert.Null(without.LockedOutUntil);
    }

    [Fact]
    public async Task ALockoutWithoutATimeFromTheAuthorityGetsTheDocumentedFifteenMinutes()
    {
        var (status, problem, headers) = await ProblemAsync(new AuthorityClientException("RECORD_CHALLENGE_LOCKED", 429, false));
        Assert.Equal(429, status);
        Assert.Equal("900", headers.RetryAfter.ToString());
        Assert.Equal(900, problem.GetProperty("retry_after_seconds").GetInt64());
        Assert.Equal("RECORD_CHALLENGE_LOCKED_UNTIL", problem.GetProperty("reason").GetString());
        var end = DateTimeOffset.Parse(problem.GetProperty("reason_parameters").GetProperty("lockedOutUntil").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(end, DateTimeOffset.UtcNow.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(15));
    }

    // ---- RECORD_CHALLENGE_REQUIRED: 403 on the content paths, only for that denial ----

    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public async Task TheAuthoritysChallengeDenialIsAlwaysThe403TheClientUnlocksFrom(int authorityStatus)
    {
        var (status, problem, _) = await ProblemAsync(new AuthorityClientException("RECORD_CHALLENGE_REQUIRED", authorityStatus, false, "internal detail"));
        Assert.Equal(403, status);
        Assert.Equal("RECORD_CHALLENGE_REQUIRED", problem.GetProperty("title").GetString());
        Assert.False(problem.GetProperty("retryable").GetBoolean());

        var (otherStatus, other, _) = await ProblemAsync(new AuthorityClientException("NOT_FOUND", 404, false));
        Assert.Equal((404, "NOT_FOUND"), (otherStatus, other.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task ACheckDeniedOnlyForTheChallengeIs403AndEveryOtherDenialKeepsItsConcealing404()
    {
        var locked = new GetRecordActivityHandler(null!, Authority(check: new PermissionDecision(false, "RECORD_CHALLENGE_REQUIRED", 9, 9, null, Guid.CreateVersion7())));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => locked.HandleAsync(Context("ZGlnZXN0"), Record, 10, Ct));
        Assert.Equal(("RECORD_CHALLENGE_REQUIRED", 403), (refused.ErrorCode, refused.HttpStatusCode));

        var other = new GetRecordActivityHandler(null!, Authority(check: new PermissionDecision(false, "PERMISSION_DENIED", 9, 9, null, Guid.CreateVersion7())));
        var concealed = await Assert.ThrowsAsync<BusinessException>(() => other.HandleAsync(Context("ZGlnZXN0"), Record, 10, Ct));
        Assert.Equal(("NOT_FOUND", 404), (concealed.ErrorCode, concealed.HttpStatusCode));
    }

    [Fact]
    public async Task TheVerifiedRecordReadPassesTheChallengeDenialOutAsThe403WithTheSessionDigest()
    {
        var users = new ConcurrentQueue<DelegatedUserContext>();
        var reader = Reader(Authority(verifyRefusal: new AuthorityClientException("RECORD_CHALLENGE_REQUIRED", 403, false), users: users));

        var refusal = await Assert.ThrowsAsync<AuthorityClientException>(() => reader.ReadAsync(Context("ZGlnZXN0"), Record, ProtectedAction.Read, Ct));

        Assert.Equal("RECORD_CHALLENGE_REQUIRED", refusal.ErrorCode);
        Assert.All(users, u => Assert.Equal("ZGlnZXN0", u.SessionDigestBase64));
        Assert.Equal(2, users.Count); // the head and the verification
        Assert.Equal(403, (await ProblemAsync(refusal)).Status);
    }

    [Fact]
    public async Task ADocumentDownloadOfALockedRecordIsThe403AndReleasesNothing()
    {
        var authority = Authority(verifyRefusal: new AuthorityClientException("RECORD_CHALLENGE_REQUIRED", 403, false));
        var reader = Reader(authority);
        var documents = new DocumentHandlers(StagedStore(), null!, null!, reader, null!, authority, TimeProvider.System, null!, null!, new DocumentStreamOptions(), null!, new BlDocSec01DocumentSecurityFake());

        var refusal = await Assert.ThrowsAsync<AuthorityClientException>(() => documents.DownloadAsync(Context("ZGlnZXN0"), Record, Guid.CreateVersion7(), null, Ct));

        var (status, problem, _) = await ProblemAsync(refusal);
        Assert.Equal((403, "RECORD_CHALLENGE_REQUIRED"), (status, problem.GetProperty("title").GetString()));
    }

    // ---- Phase C15 outstanding (OD-AI-1..6) ----

    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public async Task TheAuthoritysSetupRequiredDenialIsItsOwn403(int authorityStatus)
    {
        var (status, problem, _) = await ProblemAsync(new AuthorityClientException("RECORD_CHALLENGE_SETUP_REQUIRED", authorityStatus, false, "internal detail"));
        Assert.Equal((403, "RECORD_CHALLENGE_SETUP_REQUIRED"), (status, problem.GetProperty("title").GetString()));

        var locked = new GetRecordActivityHandler(null!, Authority(check: new PermissionDecision(false, "RECORD_CHALLENGE_SETUP_REQUIRED", 9, 9, null, Guid.CreateVersion7())));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => locked.HandleAsync(Context("ZGlnZXN0"), Record, 10, Ct));
        Assert.Equal(("RECORD_CHALLENGE_SETUP_REQUIRED", 403), (refused.ErrorCode, refused.HttpStatusCode));

        // The other new Authority refusals pass through with their own status and code.
        foreach (var (code, code409) in new[] { ("RECORD_CHALLENGE_UNLOCK_REQUIRED", 403), ("RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED", 403), ("RECORD_CHALLENGE_RECOVERY_CONFLICT", 409), ("RECORD_SECURITY_POLICY_VERSION_CONFLICT", 409), ("RECORD_CHALLENGE_MANDATORY", 409) })
        {
            var (passStatus, passProblem, _) = await ProblemAsync(new AuthorityClientException(code, code409, false, "detail"));
            Assert.Equal((code409, code), (passStatus, passProblem.GetProperty("title").GetString()));
        }
    }

    [Fact]
    public async Task TheFormSecurityPolicyRoutesForwardToTheAuthorityWithIdempotencyAndStepUpAndAreAudited()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        var form = Guid.CreateVersion7();
        authority.FormPolicy = new FormRecordSecurityPolicyState(Guid.CreateVersion7(), form, "Required", "Concealed", "Optional", "AuthorizedListing", "Required", "Concealed", 3, true);

        var get = await SendAsync("GET", $"/api/v1/form-definitions/{form:D}/security-policy", session);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.True(get.Headers.CacheControl!.NoStore);
        var body = await get.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("Required", "Concealed", 3, true), (body.GetProperty("effectiveChallengeRequirement").GetString(), body.GetProperty("effectiveDiscoveryMode").GetString(), body.GetProperty("formPolicyRevision").GetInt32(), body.GetProperty("canManagePolicy").GetBoolean()));

        Assert.Equal(HttpStatusCode.PreconditionRequired, (await SendAsync("PUT", $"/api/v1/form-definitions/{form:D}/security-policy", session, new { challengeRequirement = "Required", discoveryMode = "Concealed" })).StatusCode);
        var put = await SendAsync("PUT", $"/api/v1/form-definitions/{form:D}/security-policy", session, new { challengeRequirement = "Required", discoveryMode = "Concealed", expectedPolicyRevision = 2, useDevelopmentStepUp = true }, idempotencyKey: "c15b-form-1");
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var (_, command, key) = authority.PolicyCalls.Single(c => c.Operation == "UpdateForm");
        var update = Assert.IsType<UpdateRecordSecurityPolicyCommand>(command);
        Assert.Equal(("Required", "Concealed", 2L, "synthetic-development-step-up", "record-security-policy:c15b-form-1"), (update.ChallengeRequirement, update.DiscoveryMode, update.ExpectedPolicyRevision!.Value, update.StepUpEvidence, key));
        var recorded = Assert.Single(audit.Events);
        Assert.Equal(AuditActions.RecordSecurityPolicyUpdated, recorded.EventAction);
        Assert.Equal(AuditEventCatalog.Entries[AuditActions.RecordSecurityPolicyUpdated].Shown.Select(r => r.Key).Order(StringComparer.Ordinal), JsonDocument.Parse(recorded.EventMetadataJson).RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));

        authority.Refusal = new AuthorityClientException("NOT_FOUND", 404, false);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("GET", $"/api/v1/form-definitions/{form:D}/security-policy", session)).StatusCode);
    }

    [Fact]
    public async Task TheOrganizationPolicyRoutesForwardAndAreAudited()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        authority.OrganizationPolicy = new OrganizationRecordSecurityPolicyState(Guid.CreateVersion7(), "Required", "AuthorizedListing", 1, true);

        var get = await SendAsync("GET", "/api/v1/organizations/current/record-security-policy", session);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.True(get.Headers.CacheControl!.NoStore);
        Assert.Equal("Required", (await get.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("challengeRequirement").GetString());
        var put = await SendAsync("PUT", "/api/v1/organizations/current/record-security-policy", session, new { challengeRequirement = "Required", discoveryMode = "AuthorizedListing", useDevelopmentStepUp = true }, idempotencyKey: "c15b-org-1");
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("organization-record-security-policy:c15b-org-1", authority.PolicyCalls.Single(c => c.Operation == "UpdateOrganization").Key);
        Assert.Equal(AuditActions.OrganizationRecordSecurityPolicyUpdated, Assert.Single(audit.Events).EventAction);
    }

    [Fact]
    public async Task RecoveryRoutesForwardTheReasonOnceListOnlyNamesAndTimesAndAuditEveryTransition()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        var request = Guid.CreateVersion7();
        var requester = Guid.CreateVersion7();
        authority.Recovery = new RecordChallengeRecoveryRequestState(request, Guid.CreateVersion7(), Record, requester, "lost it on holiday", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1),
            "Requested", null, null, null, null, true);

        Assert.Equal(HttpStatusCode.PreconditionRequired, (await SendAsync("POST", $"/api/v1/form-records/{Record:D}/challenge/recovery-requests", session, new { recoveryRequestReason = "lost it on holiday" })).StatusCode);
        var created = await SendAsync("POST", $"/api/v1/form-records/{Record:D}/challenge/recovery-requests", session, new { recoveryRequestReason = "lost it on holiday" }, idempotencyKey: "c15b-request-1");
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.True(created.Headers.CacheControl!.NoStore);
        var summary = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((request, "Requested", true), (summary.GetProperty("recordChallengeRecoveryRequestId").GetGuid(), summary.GetProperty("recoveryStatusName").GetString(), summary.GetProperty("isCallerRequester").GetBoolean()));
        Assert.Equal("lost it on holiday", Assert.IsType<CreateRecordChallengeRecoveryCommand>(authority.PolicyCalls.Single(c => c.Operation == "Request").Command).RecoveryRequestReason);
        Assert.Equal("record-challenge-recovery:c15b-request-1", authority.PolicyCalls.Single(c => c.Operation == "Request").Key);
        Assert.DoesNotContain(audit.Events, e => e.EventMetadataJson.Contains("holiday", StringComparison.Ordinal)); // the reason stays with the Authority

        authority.Recovery = authority.Recovery with { RecoveryStatusName = "Approved", DecidedByUserId = Guid.CreateVersion7(), RecoveryCompletionDeadline = DateTimeOffset.UnixEpoch.AddMinutes(30), IsCallerRequester = false };
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("POST", $"/api/v1/record-challenge-recovery-requests/{request:D}/approve", session, new { useDevelopmentStepUp = true }, idempotencyKey: "c15b-approve-1")).StatusCode);
        Assert.Equal("synthetic-development-step-up", Assert.IsType<DecideRecordChallengeRecoveryCommand>(authority.PolicyCalls.Single(c => c.Operation == "approve").Command).StepUpEvidence);
        Assert.Equal("record-challenge-recovery-approve:c15b-approve-1", authority.PolicyCalls.Single(c => c.Operation == "approve").Key);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("POST", $"/api/v1/record-challenge-recovery-requests/{request:D}/reject", session, new { useDevelopmentStepUp = true }, idempotencyKey: "c15b-reject-1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("POST", $"/api/v1/record-challenge-recovery-requests/{request:D}/withdraw", session, new { useDevelopmentStepUp = true }, idempotencyKey: "c15b-withdraw-1")).StatusCode);
        Assert.Null(Assert.IsType<DecideRecordChallengeRecoveryCommand>(authority.PolicyCalls.Single(c => c.Operation == "withdraw").Command).StepUpEvidence); // withdrawing needs none
        Assert.Equal(
            [AuditActions.RecordChallengeRecoveryRequested, AuditActions.RecordChallengeRecoveryApproved, AuditActions.RecordChallengeRecoveryRejected, AuditActions.RecordChallengeRecoveryWithdrawn],
            audit.Events.Select(e => e.EventAction).ToArray());

        authority.Refusal = new AuthorityClientException("RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED", 403, false, "self-approval");
        var self = await SendAsync("POST", $"/api/v1/record-challenge-recovery-requests/{request:D}/approve", session, new { useDevelopmentStepUp = true }, idempotencyKey: "c15b-approve-2");
        Assert.Equal((HttpStatusCode.Forbidden, "RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED"), (self.StatusCode, await TitleAsync(self)));
        Assert.Equal(4, audit.Events.Count); // a refused decision is not a transition
    }

    [Fact]
    public async Task ARotationCompletingARecoveryForwardsTheRequestIdAndRecordsTheCompletion()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        authority.State = State(enabled: true);
        var recovery = Guid.CreateVersion7();

        var response = await SendAsync("PUT", $"/api/v1/form-records/{Record:D}/security/challenge", session,
            new { challengeAction = "Rotate", challengeSecret = Secret, recoveryRequestId = recovery, useDevelopmentStepUp = true }, idempotencyKey: "c15b-recover-1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(recovery, Assert.Single(authority.Configured).Command.RecoveryRequestId);
        Assert.Equal([AuditActions.RecordChallengeRotated, AuditActions.RecordChallengeRecoveryCompleted], audit.Events.Select(e => e.EventAction).ToArray());
        await AssertSecretNowhereAsync(response);
        var disable = await SendAsync("PUT", $"/api/v1/form-records/{Record:D}/security/challenge", session, new { challengeAction = "Disable", recoveryRequestId = recovery }, idempotencyKey: "c15b-recover-2");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, disable.StatusCode); // a recovery only completes a rotation
    }

    [Fact]
    public async Task TheRecordSecurityStateCarriesTheEffectivePolicySetupAndRecovery()
    {
        var session = SessionTestSupport.Issue(api, sessions);
        authority.State = State(enabled: false) with
        {
            EffectiveChallengeRequirement = "Required", EffectiveDiscoveryMode = "Concealed", IsSetupRequired = true,
            RecoveryRequest = new RecordChallengeRecoverySummary(Guid.CreateVersion7(), "Approved", DateTimeOffset.UnixEpoch.AddDays(1), DateTimeOffset.UnixEpoch.AddMinutes(30), true),
        };

        var body = await (await SendAsync("GET", $"/api/v1/form-records/{Record:D}/security", session)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(("Required", "Concealed", true), (body.GetProperty("effectiveChallengeRequirement").GetString(), body.GetProperty("effectiveDiscoveryMode").GetString(), body.GetProperty("isSetupRequired").GetBoolean()));
        Assert.Equal("Approved", body.GetProperty("recoveryRequest").GetProperty("recoveryStatusName").GetString());
    }

    [Fact]
    public void TheSearchScopeStatementCarriesTheLockedRecordCount()
    {
        var parameters = Application.Features.Search.FieldSearch.FieldSearchHandler.ScopeParameters(12, 1, 3)!;
        Assert.Equal(3L, parameters["lockedRecordCount"]);
        Assert.False(Application.Features.Search.FieldSearch.FieldSearchHandler.ScopeParameters(12, 1)!.ContainsKey("lockedRecordCount")); // older cursors
    }

    [Fact]
    public async Task MyAccessOmitsConcealedLockedRecordsAndNotificationsNeverNameThem()
    {
        var concealed = Guid.CreateVersion7();
        var visible = Guid.CreateVersion7();
        var access = new AuthorityMyAccess([new AuthorityMyAccessEntry(concealed, "Owner", null, null, null, null, false, IsConcealed: true), new AuthorityMyAccessEntry(visible, "Owner", null, null, null, null, false)], false, 7, 9);
        var shareAuthority = Proxy<IShareDetailsAuthority>((method, _) => method.Name == nameof(IShareDetailsAuthority.GetMyAccessAsync) ? Task.FromResult(access) : throw new NotSupportedException(method.Name));
        var store = Proxy<IBusinessStore>((method, _) => method.Name == nameof(IBusinessStore.BeginScopeAsync)
            ? Task.FromResult(Proxy<IBusinessScope>((scopeMethod, scopeArgs) => scopeMethod.Name switch
            {
                nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
                _ when scopeMethod.ReturnType.IsGenericType && scopeMethod.ReturnType.GetGenericTypeDefinition() == typeof(Task<>) => EmptyTask(scopeMethod.ReturnType.GetGenericArguments()[0]),
                _ => throw new NotSupportedException(scopeMethod.Name),
            }))
            : throw new NotSupportedException(method.Name));

        var mine = await new Application.Features.Sharing.MyAccess.MyAccessHandlers(store, shareAuthority).GetMyAccessAsync(Context("ZGlnZXN0"), Ct);

        Assert.Equal([visible], mine.Entries.Select(e => e.FormRecordId).ToArray());
    }

    private static object EmptyTask(Type result)
    {
        object? value = result.IsValueType ? Activator.CreateInstance(result) : result.IsGenericType && result.GetGenericTypeDefinition() == typeof(Dictionary<,>) ? Activator.CreateInstance(result)
            : result.IsGenericType && result.GetGenericTypeDefinition() == typeof(List<>) ? Activator.CreateInstance(result) : null;
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result).Invoke(null, [value])!;
    }

    // ---- helpers ----

    private static RecordChallengeState State(bool enabled, DateTimeOffset? unlockExpiresOn = null) =>
        new(Guid.CreateVersion7(), Record, enabled, enabled ? "Passphrase" : null, 4, 15, true, unlockExpiresOn);

    private static DelegatedUserContext User(string? digest) => new("https://issuer.invalid", "c15-subject", Guid.CreateVersion7(), "the-user-assertion", digest);

    private static RequestContext Context(string? digest) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "https://issuer.invalid", "c15-subject", "Tester", "assertion", Guid.CreateVersion7()) { SessionDigestBase64 = digest };

    private async Task<HttpResponseMessage> SendAsync(string method, string path, SessionTestSupport.IssuedSession session, object? body = null, string? idempotencyKey = null, bool csrf = true)
    {
        using var client = api.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("Cookie", session.Cookie);
        if (csrf && method != "GET")
        {
            request.Headers.Add(BusinessAuthentication.CsrfHeader, session.CsrfToken);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request, Ct);
    }

    private async Task AssertSecretNowhereAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Messages, m => m.Contains(Secret, StringComparison.Ordinal));
        Assert.DoesNotContain(audit.Events, e => e.EventMetadataJson.Contains(Secret, StringComparison.Ordinal) || e.EventDescription.Contains(Secret, StringComparison.Ordinal));
    }

    private static async Task<string?> TitleAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("title").GetString();

    private static async Task<(int Status, JsonElement Problem, IHeaderDictionary Headers)> ProblemAsync(Exception exception)
    {
        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        Assert.True(await new BusinessProblemHandler().TryHandleAsync(context, exception, Ct));
        context.Response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(context.Response.Body, cancellationToken: Ct);
        return (context.Response.StatusCode, document.RootElement.Clone(), context.Response.Headers);
    }

    private static AuthorityHttpClient Client(HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(AuthorityHttpClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        var factory = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        return new AuthorityHttpClient(factory, Options.Create(new AuthorityClientOptions { BaseAddress = "http://authority.invalid:8080", WorkloadIssuer = "enterpriseforms-business-api", WorkloadAudience = "authorization-authority", WorkloadSharedKeyBase64 = WorkloadKey }), TimeProvider.System);
    }

    private static VerifiedRecordReader Reader(IAuthorizationAuthorityClient authority)
    {
        var store = StagedStore();
        return new VerifiedRecordReader(store, authority, new RecordCandidateStager(store, authority, TimeProvider.System, NoWriteFaults.Instance), null!, null!);
    }

    /// <summary>An Authority whose check answers <paramref name="check"/>; heads are committed; verification refuses with <paramref name="verifyRefusal"/>.</summary>
    private static IAuthorizationAuthorityClient Authority(PermissionDecision? check = null, AuthorityClientException? verifyRefusal = null, ConcurrentQueue<DelegatedUserContext>? users = null) =>
        Proxy<IAuthorizationAuthorityClient>((method, args) =>
        {
            users?.Enqueue((DelegatedUserContext)args[0]!);
            return method.Name switch
            {
                nameof(IAuthorizationAuthorityClient.CheckPermissionAsync) => Task.FromResult(check!),
                nameof(IAuthorizationAuthorityClient.GetCommittedContentRevisionAsync) => Task.FromResult(new AcceptedContentRevision(Record, 3, Guid.CreateVersion7(), "cm9vdA==", 9, 1, 1, "Anchored", Guid.CreateVersion7())),
                nameof(IAuthorizationAuthorityClient.VerifyRecordProjectionAsync) => Task.FromException<VerifyRecordProjectionResult>(verifyRefusal!),
                _ => throw new NotSupportedException(method.Name),
            };
        });

    /// <summary>A business store whose staged reads are empty (the Authority refuses before anything would be released).</summary>
    private static IBusinessStore StagedStore() => Proxy<IBusinessStore>((method, _) => method.Name == nameof(IBusinessStore.BeginScopeAsync)
        ? Task.FromResult(Proxy<IBusinessScope>((scopeMethod, _) => scopeMethod.Name switch
        {
            nameof(IBusinessScope.FindStagedHeaderAsync) => Task.FromResult<FormRecordRevision?>(null),
            nameof(IBusinessScope.GetStagedRowsAsync) => Task.FromResult(new List<ISignedContentRow>()),
            nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
            _ => throw new NotSupportedException(scopeMethod.Name),
        }))
        : throw new NotSupportedException(method.Name));

    private static T Proxy<T>(Func<MethodInfo, object?[], object?> handler)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, Forwarder<T>>();
        ((Forwarder<T>)(object)proxy).Handler = handler;
        return proxy;
    }

    private sealed class FakeChallengeAuthority : IRecordChallengeAuthority
    {
        public RecordChallengeState? State { get; set; }

        public RecordUnlockResult? Unlock { get; set; }

        public AuthorityClientException? Refusal { get; set; }

        public ConcurrentQueue<DelegatedUserContext> Users { get; } = new();

        public ConcurrentQueue<(ConfigureRecordChallengeCommand Command, string Key)> Configured { get; } = new();

        public ConcurrentQueue<VerifyRecordChallengeCommand> Verified { get; } = new();

        public ConcurrentQueue<RevokeRecordUnlocksCommand> Revoked { get; } = new();

        public Task<RecordChallengeState> GetRecordChallengeStateAsync(DelegatedUserContext user, Guid organizationId, Guid formRecordId, CancellationToken cancellationToken)
        {
            Users.Enqueue(user);
            return Refusal is { } refusal ? Task.FromException<RecordChallengeState>(refusal) : Task.FromResult(State! with { OrganizationId = organizationId });
        }

        public Task<RecordChallengeState> ConfigureRecordChallengeAsync(DelegatedUserContext user, Guid formRecordId, ConfigureRecordChallengeCommand command, string idempotencyKey, CancellationToken cancellationToken)
        {
            Users.Enqueue(user);
            Configured.Enqueue((command, idempotencyKey));
            return Answer(State);
        }

        public Task<RecordUnlockResult> VerifyRecordChallengeAsync(DelegatedUserContext user, Guid formRecordId, VerifyRecordChallengeCommand command, CancellationToken cancellationToken)
        {
            Users.Enqueue(user);
            Verified.Enqueue(command);
            return Answer(Unlock);
        }

        public Task<RecordChallengeState> RevokeRecordUnlocksAsync(DelegatedUserContext user, Guid formRecordId, RevokeRecordUnlocksCommand command, CancellationToken cancellationToken)
        {
            Users.Enqueue(user);
            Revoked.Enqueue(command);
            return Answer(State);
        }

        private Task<T> Answer<T>(T? value)
            where T : class => Refusal is { } refusal ? Task.FromException<T>(refusal) : Task.FromResult(value!);

        // ---- Phase C15 outstanding ----

        public FormRecordSecurityPolicyState? FormPolicy { get; set; }

        public OrganizationRecordSecurityPolicyState? OrganizationPolicy { get; set; }

        public RecordChallengeRecoveryRequestState? Recovery { get; set; }

        public RecordChallengeRecoveryRequestList? RecoveryList { get; set; }

        public ConcurrentQueue<(string Operation, object? Command, string? Key)> PolicyCalls { get; } = new();

        public Task<FormRecordSecurityPolicyState> GetFormRecordSecurityPolicyAsync(DelegatedUserContext user, Guid organizationId, Guid formDefinitionId, CancellationToken cancellationToken)
        {
            Users.Enqueue(user);
            PolicyCalls.Enqueue(("GetForm", formDefinitionId, null));
            return Answer(FormPolicy);
        }

        public Task<FormRecordSecurityPolicyState> UpdateFormRecordSecurityPolicyAsync(DelegatedUserContext user, Guid formDefinitionId, UpdateRecordSecurityPolicyCommand command, string idempotencyKey, CancellationToken cancellationToken)
        {
            Users.Enqueue(user);
            PolicyCalls.Enqueue(("UpdateForm", command, idempotencyKey));
            return Answer(FormPolicy);
        }

        public Task<OrganizationRecordSecurityPolicyState> GetOrganizationRecordSecurityPolicyAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken)
        {
            Users.Enqueue(user);
            PolicyCalls.Enqueue(("GetOrganization", organizationId, null));
            return Answer(OrganizationPolicy);
        }

        public Task<OrganizationRecordSecurityPolicyState> UpdateOrganizationRecordSecurityPolicyAsync(DelegatedUserContext user, UpdateRecordSecurityPolicyCommand command, string idempotencyKey, CancellationToken cancellationToken)
        {
            Users.Enqueue(user);
            PolicyCalls.Enqueue(("UpdateOrganization", command, idempotencyKey));
            return Answer(OrganizationPolicy);
        }

        public Task<RecordChallengeRecoveryRequestState> RequestRecordChallengeRecoveryAsync(DelegatedUserContext user, Guid formRecordId, CreateRecordChallengeRecoveryCommand command, string idempotencyKey, CancellationToken cancellationToken)
        {
            Users.Enqueue(user);
            PolicyCalls.Enqueue(("Request", command, idempotencyKey));
            return Answer(Recovery);
        }

        public Task<RecordChallengeRecoveryRequestList> ListRecordChallengeRecoveryRequestsAsync(DelegatedUserContext user, Guid organizationId, string? status, CancellationToken cancellationToken)
        {
            Users.Enqueue(user);
            PolicyCalls.Enqueue(("List", status, null));
            return Answer(RecoveryList);
        }

        public Task<RecordChallengeRecoveryRequestState> DecideRecordChallengeRecoveryAsync(DelegatedUserContext user, Guid recoveryRequestId, string decision, DecideRecordChallengeRecoveryCommand command, string idempotencyKey, CancellationToken cancellationToken)
        {
            Users.Enqueue(user);
            PolicyCalls.Enqueue((decision, command, idempotencyKey));
            return Answer(Recovery);
        }
    }

    /// <summary>The business store as the handlers use it: one scope per audit event, captured on commit.</summary>
    private sealed class AuditCapture
    {
        public AuditCapture() => Store = Proxy<IBusinessStore>((method, _) => method.Name == nameof(IBusinessStore.BeginScopeAsync) ? Task.FromResult(NewScope()) : throw new NotSupportedException(method.Name));

        public IBusinessStore Store { get; }

        public ConcurrentQueue<AuditEvent> Events { get; } = new();

        private IBusinessScope NewScope()
        {
            var pending = new List<AuditEvent>();
            return Proxy<IBusinessScope>((method, args) =>
            {
                switch (method.Name)
                {
                    case nameof(IBusinessScope.AddAuditEvent):
                        pending.Add((AuditEvent)args[0]!);
                        return null;
                    case nameof(IBusinessScope.CommitAsync):
                        pending.ForEach(Events.Enqueue);
                        return Task.CompletedTask;
                    case nameof(IAsyncDisposable.DisposeAsync):
                        return ValueTask.CompletedTask;
                    default:
                        throw new NotSupportedException(method.Name);
                }
            });
        }
    }

    /// <summary>A recording Authority endpoint: answers every request with one status and body.</summary>
    private sealed class Wire(int status, string body) : HttpMessageHandler
    {
        public sealed record Seen(string Method, string PathAndQuery, Dictionary<string, string> Headers, string? Body);

        public string Body { get; set; } = body;

        public int? RetryAfterSeconds { get; init; }

        public List<Seen> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new Seen(request.Method.Method, request.RequestUri!.PathAndQuery, request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase),
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
            if (RetryAfterSeconds is { } seconds)
            {
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            }

            return response;
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Capturing(this);

        public void Dispose()
        {
        }

        private sealed class Capturing(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner.Messages.Enqueue(formatter(state, exception) + " " + exception);
        }
    }
}
