using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Contracts.V1;
using Xunit;
using W = AuthorizationAuthority.Tests.DocumentPinWorld;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a secret hygiene (§5.7): a PIN travels once in a request body and is never printed, journalled, stored, echoed or logged.
/// The requests redact it in ToString; after a scenario that sets, verifies, mistypes and changes PINs, no journal body, command row, intent,
/// registration, unlock, attempt row or refusal contains any test PIN; and the Authority host has no request or body logging.
/// </summary>
public sealed class DocumentPinSecretHygieneTests
{
    private const string WeakPin = "251299";

    private static readonly string[] Secrets = [W.Pin, W.OtherPin, W.WrongPin, WeakPin];

    [Fact]
    public void EveryRequestCarryingAPinRedactsItWhenPrinted()
    {
        var id = Guid.CreateVersion7();
        object[] requests =
        [
            new VerifyDocumentPinRequest(id, id, id, W.Pin, 15),
            new DocumentPinCommandPayload(id, W.Pin, 1, "step-up-secret"),
            new UnprotectDocumentPayload(id, 1, "step-up-secret"),
            new ReadmitDocumentPinUserPayload(id, id, 1, "step-up-secret"),
            new RegisterDocumentIntentRequest(id, id, id, DocumentIntentKinds.NewDocument, 10, "upload", DocumentSecurityLevels.Protected, DocumentPin: W.Pin),
        ];

        foreach (var request in requests)
        {
            var text = request.ToString()!;
            Assert.DoesNotContain(W.Pin, text, StringComparison.Ordinal);
            Assert.DoesNotContain("step-up-secret", text, StringComparison.Ordinal);
            Assert.Contains("[redacted]", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ASecurityCommandRequestNeverPrintsItsPayload()
    {
        // AI review m-8: the command request carries the PIN and the step-up evidence inside its payload.
        var id = Guid.CreateVersion7();
        var request = new SecurityCommandRequest(id, SecurityCommandKind.ChangeDocumentPin, new ResourceRef(ResourceKind.FormRecord, id), 3,
            JsonSerializer.SerializeToElement(new DocumentPinCommandPayload(id, W.Pin, 1, "step-up-secret"), CanonicalJson.Options), "reason");
        var text = request.ToString();
        Assert.DoesNotContain(W.Pin, text, StringComparison.Ordinal);
        Assert.DoesNotContain("step-up-secret", text, StringComparison.Ordinal);
        Assert.Contains("CommandPayload = [redacted]", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryContractRecordCarryingAPinASecretOrStepUpEvidenceRedactsItWhenPrinted()
    {
        // AI review m-8: every record of the Authority contracts with such a member, found by reflection (so a new one cannot be missed).
        string[] secretMembers = ["DocumentPin", "ChallengeSecret", "StepUpEvidence"];
        var records = typeof(SecurityCommandRequest).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.GetMethod("<Clone>$") is not null && t.GetProperties().Any(p => secretMembers.Contains(p.Name) && p.PropertyType == typeof(string)))
            .ToList();
        Assert.True(records.Count >= 30, $"only {records.Count} records found");
        foreach (var type in records)
        {
            var instance = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            foreach (var property in type.GetProperties().Where(p => secretMembers.Contains(p.Name) && p.PropertyType == typeof(string)))
            {
                property.SetValue(instance, W.Pin);
            }

            var text = instance.ToString()!;
            Assert.False(text.Contains(W.Pin, StringComparison.Ordinal), $"{type.Name} prints a secret member");
            Assert.Contains("[redacted]", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task NoTestPinAppearsAnywhereTheAuthorityKeepsOrReturnsText()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var secured = await w.AddDocumentAsync(DocumentSecurityLevels.Secured, fill: 6);
        w.Allow(w.Other);
        await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin, w.Other));
        await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent(pin: WeakPin)));
        await w.RefusedAsync(() => w.ChangePinAsync(doc, WeakPin));
        await w.RefusedAsync(() => w.ChangePinAsync(doc, W.OtherPin, user: w.Other));
        var unlock = await w.VerifyAsync(doc);
        await w.ChangePinAsync(doc);
        await w.VerifyAsync(doc, W.OtherPin, w.Other);
        await w.ProtectAsync(secured, W.Pin);
        await w.ReleaseAsync(doc);

        var surfaces = new List<string>();
        surfaces.AddRange(w.Store.Journal.Select(e => e.JournalEventBodyJson));
        surfaces.AddRange(w.Store.Commands.Select(c => c.CommandPayloadJson + "|" + c.CommandReasonText + "|" + c.RejectionReasonCode));
        surfaces.Add(JsonSerializer.Serialize(w.Store.DocumentIntents));
        surfaces.Add(JsonSerializer.Serialize(w.Store.DocumentRegistrations));
        surfaces.Add(JsonSerializer.Serialize(w.Store.DocumentUnlocks));
        surfaces.Add(JsonSerializer.Serialize(w.Store.DocumentPinAttempts));
        surfaces.Add(JsonSerializer.Serialize(unlock));
        surfaces.AddRange(w.Refusals.Select(r => r.ToString() + "|" + r.Detail));

        Assert.NotEmpty(w.Refusals);
        foreach (var surface in surfaces)
        {
            foreach (var secret in Secrets)
            {
                Assert.DoesNotContain(secret, surface, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void TheAuthorityHostHasNoRequestOrBodyLogging()
    {
        var api = RepositoryRoot("src", "authority", "AuthorizationAuthority.Api");
        var sources = Directory.EnumerateFiles(api, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(sources);
        foreach (var file in sources)
        {
            var text = File.ReadAllText(file);
            foreach (var forbidden in new[] { "AddHttpLogging", "UseHttpLogging", "AddW3CLogging", "UseW3CLogging", "EnableSensitiveDataLogging", "HttpLoggingFields" })
            {
                Assert.False(text.Contains(forbidden, StringComparison.Ordinal), $"{Path.GetFileName(file)} enables {forbidden}");
            }
        }

        // The document security endpoints log nothing at all (the PIN is in the verification body).
        var endpoints = File.ReadAllText(Path.Combine(api, "Features", "DocumentSecurity", "DocumentSecurityEndpoints.cs"));
        Assert.DoesNotContain("ILogger", endpoints, StringComparison.Ordinal);
        Assert.DoesNotContain(".Log", endpoints, StringComparison.Ordinal);
        foreach (var settings in Directory.EnumerateFiles(api, "appsettings*.json"))
        {
            Assert.DoesNotContain("HttpLogging", File.ReadAllText(settings), StringComparison.Ordinal);
        }
    }

    private static string RepositoryRoot(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CLAUDE.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine([directory?.FullName ?? throw new InvalidOperationException("repository root not found"), .. parts]);
    }
}
