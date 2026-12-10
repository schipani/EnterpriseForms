using System.Collections.Concurrent;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Documents.Pins;
using EnterpriseForms.Contracts.Features;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C14FormsWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// BL-DOCSEC-01 DS-2b: the business PIN surface is a pass-through to the Authority. A PIN reaches only the Authority request body; it is never part of
/// an idempotency key, a printed request or a response; commands are bound to the registration revision and the Authority's refusals pass through.
/// </summary>
public sealed class BlDocSec01Ds2bPinTests
{
    private const string Pin = "483926";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RequestContext Owner() => new(Guid.CreateVersion7(), Guid.CreateVersion7(), "https://issuer.invalid", "owner", "Owner", "assertion", Guid.CreateVersion7());

    private static (DocumentPinHandlers Handlers, BlDocSec01DocumentSecurityFake Security, ConcurrentQueue<(SecurityCommandRequest Request, string Key)> Commands) Handlers(Exception? submitRefusal = null)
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
            return submitRefusal is { } refusal
                ? Task.FromException<SecurityCommandResult>(refusal)
                : Task.FromResult(new SecurityCommandResult(Guid.CreateVersion7(), SecurityCommandStatus.Effective, 22, 22, "Open", null, Guid.CreateVersion7()));
        });
        return (new DocumentPinHandlers(security, new AuthorityCommandAwaiter(authority, TimeProvider.System)), security, commands);
    }

    [Fact]
    public async Task AProtectCommandCarriesThePinOnlyInThePayloadAndNeverInTheIdempotencyKey()
    {
        var (handlers, _, commands) = Handlers();
        var record = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();

        var response = await handlers.ProtectAsync(Owner(), record, attachment, new SetDocumentPinRequest(Pin, " set ", UseDevelopmentStepUp: true), 3, "key-pin-0001-abcd", Ct);

        var (request, key) = Assert.Single(commands);
        Assert.Equal(SecurityCommandKind.ProtectDocument, request.CommandKind);
        Assert.Equal((ProtectedResourceKind.FormRecord, record), (request.Resource.ResourceKind, request.Resource.ResourceId));
        Assert.Equal(21, request.ExpectedAuthorizationRevision); // the revision read from the Authority's own PIN state
        Assert.Equal("set", request.ChangeReason);
        Assert.Equal("document-pin:key-pin-0001-abcd", key);
        Assert.DoesNotContain(Pin, key, StringComparison.Ordinal);
        var payload = request.CommandPayload;
        Assert.Equal(attachment, payload.GetProperty("file_attachment_id").GetGuid());
        Assert.Equal(Pin, payload.GetProperty("document_pin").GetString());
        Assert.Equal(3, payload.GetProperty("expected_registration_revision").GetInt64());
        Assert.Equal("synthetic-development-step-up", payload.GetProperty("step_up_evidence").GetString());
        Assert.DoesNotContain(Pin, JsonSerializer.Serialize(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChangeRemoveAndReadmitAreTheirOwnCommandsBoundToTheRegistrationRevision()
    {
        var (handlers, _, commands) = Handlers();
        var record = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();

        await handlers.ChangeAsync(Owner(), record, attachment, new SetDocumentPinRequest("739264"), 4, "key-pin-0002-abcd", Ct);
        await handlers.RemoveAsync(Owner(), record, attachment, new RemoveDocumentPinRequest(), 5, "key-pin-0003-abcd", Ct);
        await handlers.ReadmitAsync(Owner(), record, attachment, new ReadmitDocumentPinUserRequest(user), 6, "key-pin-0004-abcd", Ct);

        var all = commands.ToArray();
        Assert.Equal([SecurityCommandKind.ChangeDocumentPin, SecurityCommandKind.UnprotectDocument, SecurityCommandKind.ReadmitDocumentPinUser], all.Select(c => c.Request.CommandKind).ToArray());
        Assert.Equal([4L, 5L, 6L], all.Select(c => c.Request.CommandPayload.GetProperty("expected_registration_revision").GetInt64()).ToArray());
        Assert.False(all[1].Request.CommandPayload.TryGetProperty("document_pin", out _));
        Assert.Equal(user, all[2].Request.CommandPayload.GetProperty("readmitted_authority_user_id").GetGuid());
        Assert.All(all, c => Assert.False(c.Request.CommandPayload.TryGetProperty("step_up_evidence", out _))); // no step-up evidence unless asked
    }

    [Fact]
    public async Task VerificationForwardsThePinOnceReturnsOnlyTheExpiryAndPassesRefusalsThrough()
    {
        var (handlers, security, _) = Handlers();
        var record = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();

        var unlock = await handlers.VerifyAsync(Owner(), record, attachment, new VerifyDocumentPinBody(Pin, 30), Ct);

        var forwarded = Assert.Single(security.Verifications);
        Assert.Equal((record, attachment, Pin, 30), (forwarded.FormRecordId, forwarded.FileAttachmentId, forwarded.DocumentPin, forwarded.UnlockLifetimeMinutes));
        Assert.True(unlock.UnlockExpiresOn > DateTimeOffset.UtcNow);
        Assert.Equal(["UnlockExpiresOn"], typeof(DocumentUnlockResponse).GetProperties().Select(p => p.Name).ToArray()); // no unlock identity, no revision

        security.PinThrows = new AuthorityClientException("DOCUMENT_PIN_FAILED", 401, false);
        var failed = await Assert.ThrowsAsync<BusinessException>(() => handlers.VerifyAsync(Owner(), record, attachment, new VerifyDocumentPinBody("000000"), Ct));
        Assert.Equal(("DOCUMENT_PIN_FAILED", 401), (failed.ErrorCode, failed.HttpStatusCode));
        security.PinThrows = new AuthorityClientException("DOCUMENT_PIN_LOCKED", 429, true);
        var locked = await Assert.ThrowsAsync<BusinessException>(() => handlers.VerifyAsync(Owner(), record, attachment, new VerifyDocumentPinBody(Pin), Ct));
        Assert.Equal("DOCUMENT_PIN_LOCKED", locked.ErrorCode);
    }

    [Fact]
    public async Task ARefusedCommandAndAnUnreadableStateFailClosedWithoutSubmittingAnything()
    {
        var (handlers, security, commands) = Handlers(new AuthorityClientException("DOCUMENT_REGISTRATION_REVISION_STALE", 409, false));
        var record = Guid.CreateVersion7();
        var attachment = Guid.CreateVersion7();

        var stale = await Assert.ThrowsAsync<BusinessException>(() => handlers.ChangeAsync(Owner(), record, attachment, new SetDocumentPinRequest(Pin), 1, "key-pin-0005-abcd", Ct));
        Assert.Equal(("DOCUMENT_REGISTRATION_REVISION_STALE", 409), (stale.ErrorCode, stale.HttpStatusCode));

        commands.Clear();
        security.PinThrows = new AuthorityClientException("NOT_FOUND", 404, false);
        var hidden = await Assert.ThrowsAsync<BusinessException>(() => handlers.ProtectAsync(Owner(), record, attachment, new SetDocumentPinRequest(Pin), 1, "key-pin-0006-abcd", Ct));
        Assert.Equal(404, hidden.HttpStatusCode);
        Assert.Empty(commands);
        var overlong = await Assert.ThrowsAsync<BusinessException>(() => Handlers().Handlers.RemoveAsync(Owner(), record, attachment, new RemoveDocumentPinRequest(new string('x', 2001)), 1, "key-pin-0007-abcd", Ct));
        Assert.Equal(422, overlong.HttpStatusCode);
    }

    [Fact]
    public void ARequestCarryingAPinNeverPrintsIt()
    {
        var texts = new object[]
        {
            new VerifyDocumentPinBody(Pin, 15),
            new SetDocumentPinRequest(Pin, "reason"),
            new BeginUploadRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), "a.pdf", "application/pdf", 10, null, null, "Protected", Pin),
            new RegisterDocumentIntentRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "NewDocument", 10, "ref", "Protected", DocumentPin: Pin),
            new VerifyDocumentPinRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Pin),
        };
        foreach (var text in texts)
        {
            Assert.DoesNotContain(Pin, text.ToString(), StringComparison.Ordinal);
            Assert.Contains("[redacted]", text.ToString(), StringComparison.Ordinal);
        }
    }
}
