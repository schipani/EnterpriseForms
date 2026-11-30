using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EnterpriseForms.SecurityTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Harness;

/// <summary>
/// Phase C13 final closure (C-221; AC-C13-07, -08, -09, -15): rebuilds a downloaded C12 JsonArchive with an edited manifest or edited entries
/// and signs its export statement again — with the stack's SYNTHETIC export seal test key (the published Development/Testing key that the
/// security-test stack imports into Vault Transit, read from <c>compose.security-test.yaml</c>, never a production key), to exercise the
/// importer's own checks behind a valid signature (a compromised or faulty signer), or with a fresh key the deployment does not pin, to
/// exercise an unknown signing key. Only the manifest digest and, for an unknown key, the key name change in the statement; the copy in the
/// signature document is kept equal to it. Release-testing only (C-131).
/// </summary>
public static class C13ArchiveForge
{
    public const string SignatureEntry = "manifest.signature.json";

    public const string ManifestEntry = "manifest.json";

    public const string PinnedKeyName = "export-manifest-seal-v1";

    /// <summary>The stack's synthetic export seal key (PKCS#8 from the security-test compose file; Development/Testing only).</summary>
    public static ECDsa SyntheticSealKey()
    {
        var compose = File.ReadAllText(Path.Combine(ComposeStack.DockerDirectory, "compose.security-test.yaml"));
        var match = Regex.Match(compose, @"EXPORT_SEAL_TEST_KEY:\s*([A-Za-z0-9+/=]+)");
        Assert.True(match.Success, "the synthetic export seal test key is not in compose.security-test.yaml");
        var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(match.Groups[1].Value), out _);
        return key;
    }

    /// <summary>
    /// Rebuilds <paramref name="archive"/>: <paramref name="editEntries"/> changes entries (and the manifest's matching digests through
    /// <see cref="ReplaceDocumentVersion"/>), <paramref name="editManifest"/> edits the parsed manifest, then the statement is signed by
    /// <paramref name="key"/>, under <paramref name="keyName"/> when given.
    /// </summary>
    public static byte[] Resign(byte[] archive, ECDsa key, Action<JsonObject>? editManifest = null, Action<C13StoredZip, JsonObject>? editEntries = null, string? keyName = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        var zip = C13StoredZip.Read(archive);
        var manifest = JsonNode.Parse(zip[ManifestEntry].Data)!.AsObject();
        editEntries?.Invoke(zip, manifest);
        editManifest?.Invoke(manifest);
        var manifestBytes = Encoding.UTF8.GetBytes(manifest.ToJsonString());
        var oldManifestHex = Convert.ToHexStringLower(SHA256.HashData(zip[ManifestEntry].Data));
        var newManifestHex = Convert.ToHexStringLower(SHA256.HashData(manifestBytes));
        zip[ManifestEntry].Data = manifestBytes;

        var signature = JsonNode.Parse(zip[SignatureEntry].Data)!.AsObject();
        var statementText = Encoding.UTF8.GetString(Convert.FromBase64String(signature["statementBase64"]!.GetValue<string>()));
        Assert.Contains(oldManifestHex, statementText, StringComparison.Ordinal);
        statementText = statementText.Replace(oldManifestHex, newManifestHex, StringComparison.Ordinal);
        if (keyName is not null)
        {
            Assert.Contains("\"" + PinnedKeyName + "\"", statementText, StringComparison.Ordinal);
            statementText = statementText.Replace("\"" + PinnedKeyName + "\"", "\"" + keyName + "\"", StringComparison.Ordinal);
            signature["signingKeyName"] = keyName;
        }

        var statement = Encoding.UTF8.GetBytes(statementText);
        signature["statementBase64"] = Convert.ToBase64String(statement);
        signature["signatureBase64"] = Convert.ToBase64String(key.SignData(statement, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        if (signature["statement"] is JsonObject copy && copy["manifestSha256"] is not null)
        {
            copy["manifestSha256"] = newManifestHex;
        }

        zip[SignatureEntry].Data = Encoding.UTF8.GetBytes(signature.ToJsonString());
        return zip.Write();
    }

    /// <summary>The manifest's records (id and child ids).</summary>
    public static List<(Guid Id, Guid Form, JsonArray Children)> Records(JsonObject manifest) =>
        manifest["records"]!.AsArray().Select(r => (Guid.Parse(r!["formRecordId"]!.GetValue<string>()), Guid.Parse(r["formDefinitionId"]!.GetValue<string>()), r["childFormRecordIds"]!.AsArray())).ToList();

    /// <summary>
    /// Edits <c>records/{recordId}.json</c> with <paramref name="edit"/> and sets the manifest entry's digest and length to the new bytes (the
    /// manifest's own record list is edited separately, through <see cref="Resign"/>'s manifest edit).
    /// </summary>
    public static void EditRecordEntry(C13StoredZip zip, JsonObject manifest, Guid recordId, Action<JsonObject> edit)
    {
        ArgumentNullException.ThrowIfNull(zip);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(edit);
        var name = "records/" + recordId.ToString("D") + ".json";
        var record = JsonNode.Parse(zip[name].Data)!.AsObject();
        edit(record);
        var bytes = Encoding.UTF8.GetBytes(record.ToJsonString());
        var entry = manifest["entries"]!.AsArray().Single(e => e!["entryName"]!.GetValue<string>() == name)!.AsObject();
        zip[name].Data = bytes;
        entry["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes));
        entry["byteLength"] = bytes.LongLength;
    }

    /// <summary>
    /// Replaces the bytes of document <paramref name="versionNumber"/> (the only document of the archive, or of <paramref name="fileAttachmentId"/>)
    /// with <paramref name="bytes"/>, and the manifest's document and entry digests and lengths with theirs, so the signed manifest covers them.
    /// </summary>
    public static void ReplaceDocumentVersion(C13StoredZip zip, JsonObject manifest, int versionNumber, byte[] bytes, Guid? fileAttachmentId = null)
    {
        ArgumentNullException.ThrowIfNull(zip);
        ArgumentNullException.ThrowIfNull(manifest);
        var document = manifest["documents"]!.AsArray().Single(d => d!["versionNumber"]!.GetValue<int>() == versionNumber
            && (fileAttachmentId is null || Guid.Parse(d["fileAttachmentId"]!.GetValue<string>()) == fileAttachmentId))!.AsObject();
        var oldSha = document["sha256"]!.GetValue<string>();
        var entry = manifest["entries"]!.AsArray().Single(e => e!["sha256"]!.GetValue<string>() == oldSha && e["entryName"]!.GetValue<string>().StartsWith("documents/", StringComparison.Ordinal))!.AsObject();
        var newSha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        zip[entry["entryName"]!.GetValue<string>()].Data = bytes;
        document["sha256"] = newSha;
        document["byteLength"] = bytes.LongLength;
        entry["sha256"] = newSha;
        entry["byteLength"] = bytes.LongLength;

        // The record entry lists its document versions with the same digest and length.
        var recordId = Guid.Parse(document["formRecordId"]!.GetValue<string>());
        EditRecordEntry(zip, manifest, recordId, record =>
        {
            foreach (var listed in record["documents"]!.AsArray().Where(d => d!["sha256"]!.GetValue<string>() == oldSha))
            {
                listed!["sha256"] = newSha;
                listed["byteLength"] = bytes.LongLength;
            }
        });
    }
}
