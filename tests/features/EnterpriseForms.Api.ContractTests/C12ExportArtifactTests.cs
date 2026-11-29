using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Infrastructure.Features.Documents;
using EnterpriseForms.Infrastructure.Features.Exports;
using EnterpriseForms.Integrity.Exports;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C12 WP2 (WP-0 §3.7, §3.11; AC-C12-05, AC-C12-07, AC-C12-11): the export part cipher (Envelope v2 construction, export AAD domain,
/// key commitment, fresh key per attempt, export-artifact purpose), the framed entries, the CSV writer, the entry-name sanitizer, the
/// deterministic stored ZIP and the state machine.
/// </summary>
public sealed class C12ExportArtifactTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly Guid Organization = Guid.CreateVersion7();
    private static readonly Guid Job = Guid.CreateVersion7();
    private static readonly string[] IdentityRefusals = ["PART_IDENTITY_MISMATCH", "PART_KEY_MISMATCH", "PART_MALFORMED"];
    private static readonly string[] UnsafeNames = ["/abs", "a/../b", "a\\b", "a//b", "a/./b", "", "c:x"];

    private static LocalDevelopmentKeyProvider Keys(byte[]? kek = null) => new(Options.Create(new EncryptionOptions
    {
        KeyProvider = EncryptionOptions.LocalDevelopmentProviderName,
        LocalDevelopmentKekBase64 = Convert.ToBase64String(kek ?? RandomNumberGenerator.GetBytes(32)),
        LocalDevelopmentKeyReference = "local-dev-kek-v1",
    }));

    private static async Task<(ExportSealedPart Part, ExportPartIdentity Identity)> SealAsync(ExportArtifactCipher cipher, byte[] plaintext, int sequence = 1, bool final = false, Guid? organization = null, Guid? job = null)
    {
        var identity = new ExportPartIdentity(organization ?? Organization, job ?? Job, sequence, Guid.CreateVersion7(), final);
        await using var encryptor = await cipher.BeginPartAsync(identity, Ct);
        for (var offset = 0; offset < plaintext.Length; offset += 77_777)
        {
            await encryptor.Plaintext.WriteAsync(plaintext.AsMemory(offset, Math.Min(77_777, plaintext.Length - offset)), Ct);
        }

        return (await encryptor.CompleteAsync(Ct), identity);
    }

    private static async Task<byte[]> OpenAsync(ExportArtifactCipher cipher, ExportSealedPart part, ExportPartIdentity identity, byte[]? ciphertext = null, string? reference = null, byte[]? wrapped = null)
    {
        using var sink = new MemoryStream();
        await cipher.DecryptPartAsync(new MemoryStream(ciphertext ?? part.Ciphertext), sink, identity, reference ?? part.EncryptionKeyReference, wrapped ?? part.WrappedDataKey, Ct);
        return sink.ToArray();
    }

    // ---------------------------------------------------------------- the part cipher

    [Fact]
    public async Task APartRoundTripsUnderTheExportArtifactPurposeAndTheStoredBytesAreCiphertextOnly()
    {
        var cipher = new ExportArtifactCipher(Keys());
        var plaintext = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Confidential narrative value. ", 80_000))); // > 2 MiB: several segments
        var (part, identity) = await SealAsync(cipher, plaintext);

        Assert.Equal(plaintext, await OpenAsync(cipher, part, identity));
        Assert.Contains(":export-artifact:", part.EncryptionKeyReference, StringComparison.Ordinal);
        Assert.Equal(-1, part.Ciphertext.AsSpan().IndexOf("Confidential narrative"u8));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(part.Ciphertext)), part.CiphertextSha256Hex);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(plaintext)), part.PlaintextSha256Hex);
        Assert.Equal(plaintext.Length, part.PlaintextByteLength);
    }

    [Theory]
    [InlineData("organization")]
    [InlineData("job")]
    [InlineData("sequence")]
    [InlineData("attempt")]
    [InlineData("final")]
    public async Task EveryElementOfTheAadIdentityIsBound(string element)
    {
        var cipher = new ExportArtifactCipher(Keys());
        var (part, identity) = await SealAsync(cipher, RandomNumberGenerator.GetBytes(5000), sequence: 2);
        var wrong = element switch
        {
            "organization" => identity with { OrganizationId = Guid.CreateVersion7() },
            "job" => identity with { ExportJobId = Guid.CreateVersion7() },
            "sequence" => identity with { PartSequence = 3 },
            "attempt" => identity with { PartAttemptId = Guid.CreateVersion7() },
            _ => identity with { FinalPart = true },
        };

        var error = await Assert.ThrowsAsync<ExportPartAuthenticationException>(() => OpenAsync(cipher, part, wrong));
        Assert.Contains(error.ReasonCode, IdentityRefusals);
    }

    [Theory]
    [InlineData("flip-segment")]
    [InlineData("truncate-last-segment")]
    [InlineData("reorder-segments")]
    [InlineData("drop-final-flag")]
    [InlineData("flip-commitment")]
    public async Task EveryTamperClassFailsAuthentication(string tamper)
    {
        var cipher = new ExportArtifactCipher(Keys());
        var plaintext = RandomNumberGenerator.GetBytes((2 * 1024 * 1024) + 500); // three segments
        var (part, identity) = await SealAsync(cipher, plaintext);
        var bytes = (byte[])part.Ciphertext.Clone();
        var headerLength = bytes.Length - Segments(bytes, plaintext.Length).Sum(s => s.Length);
        var segments = Segments(bytes, plaintext.Length);
        byte[] tampered = tamper switch
        {
            "flip-segment" => Flip(bytes, headerLength + 100),
            "truncate-last-segment" => bytes[..(bytes.Length - segments[^1].Length)],
            "reorder-segments" => [.. bytes[..headerLength], .. segments[1], .. segments[0], .. segments[2]],
            "drop-final-flag" => bytes[..(bytes.Length - 1)],
            _ => Flip(bytes, headerLength - 60),
        };

        await Assert.ThrowsAsync<ExportPartAuthenticationException>(() => OpenAsync(cipher, part, identity, tampered));
    }

    private static byte[] Flip(byte[] bytes, int index)
    {
        var copy = (byte[])bytes.Clone();
        copy[index] ^= 0x40;
        return copy;
    }

    /// <summary>Splits the segment stream (after the header) into [u32 length][ciphertext][tag] frames.</summary>
    private static List<byte[]> Segments(byte[] part, int plaintextLength)
    {
        const int segment = 1024 * 1024;
        var lengths = new List<int>();
        for (var remaining = plaintextLength; remaining > 0; remaining -= segment)
        {
            lengths.Add(Math.Min(segment, remaining));
        }

        var total = lengths.Sum(l => 4 + l + 16);
        var offset = part.Length - total;
        var result = new List<byte[]>();
        foreach (var length in lengths)
        {
            result.Add(part[offset..(offset + 4 + length + 16)]);
            offset += 4 + length + 16;
        }

        return result;
    }

    [Fact]
    public async Task ARegeneratedPartNeverReusesAKeyAndAnotherAttemptsCiphertextOrKeyDoesNotOpen()
    {
        var cipher = new ExportArtifactCipher(Keys());
        var plaintext = RandomNumberGenerator.GetBytes(4096);
        var (first, firstIdentity) = await SealAsync(cipher, plaintext, sequence: 1);
        var (second, secondIdentity) = await SealAsync(cipher, plaintext, sequence: 1);

        Assert.NotEqual(Convert.ToHexString(first.WrappedDataKey), Convert.ToHexString(second.WrappedDataKey));
        Assert.NotEqual(first.CiphertextSha256Hex, second.CiphertextSha256Hex);
        // An uncommitted attempt substituted for the committed one (same job and sequence) fails the attempt binding (C12-DR2-7).
        await Assert.ThrowsAsync<ExportPartAuthenticationException>(() => OpenAsync(cipher, first, firstIdentity, second.Ciphertext));
        await Assert.ThrowsAsync<ExportPartAuthenticationException>(() => OpenAsync(cipher, first, firstIdentity, wrapped: second.WrappedDataKey));
        Assert.Equal(plaintext, await OpenAsync(cipher, second, secondIdentity));
    }

    [Fact]
    public async Task AKeyOfAnotherPurposeOrOrganizationCannotOpenAPart()
    {
        var kek = RandomNumberGenerator.GetBytes(32);
        var keys = Keys(kek);
        var cipher = new ExportArtifactCipher(keys);
        var (part, identity) = await SealAsync(cipher, RandomNumberGenerator.GetBytes(100));

        // The document key of the same organization wraps a seed, presented as the part's key: refused (the reference names another purpose).
        var documentWrap = await keys.WrapDataKeyAsync(new DataKeyScope(Organization, EncryptionKeyPurpose.Document), RandomNumberGenerator.GetBytes(32), Ct);
        await Assert.ThrowsAsync<ExportPartAuthenticationException>(() => OpenAsync(cipher, part, identity, reference: documentWrap.KeyReference, wrapped: documentWrap.WrappedKeyBytes));
        // A different key-encryption key (another deployment) cannot unwrap the part key.
        await Assert.ThrowsAnyAsync<Exception>(() => OpenAsync(new ExportArtifactCipher(Keys()), part, identity));
    }

    // ---------------------------------------------------------------- framed entries

    [Fact]
    public async Task FramesRoundTripAndATrailerMismatchOrATruncatedFrameIsRefused()
    {
        using var buffer = new MemoryStream();
        var writer = new ExportFrameWriter(buffer);
        await writer.WriteWholeAsync("records/a.json", "{}"u8.ToArray(), Ct);
        await writer.BeginAsync(ExportFrames.ChunkWithMore, "documents/x/1/f.bin", 3, Ct);
        await writer.WriteAsync(new byte[] { 1, 2, 3 }, Ct);
        await writer.EndAsync(Ct);
        var bytes = buffer.ToArray();

        var names = new List<string>();
        var parser = new ExportFrameParserStream((h, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, (h, _) => { names.Add(h.Name + ":" + h.Kind); return Task.CompletedTask; });
        await parser.WriteAsync(bytes, Ct);
        parser.Complete();
        Assert.Equal(["records/a.json:1", "documents/x/1/f.bin:2"], names);

        var tampered = (byte[])bytes.Clone();
        tampered[^1] ^= 0x01;
        var refusing = new ExportFrameParserStream((_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask);
        Assert.Equal("FRAME_TRAILER_MISMATCH", (await Assert.ThrowsAsync<ExportArtifactFormatException>(() => refusing.WriteAsync(tampered, Ct).AsTask())).ReasonCode);

        var truncated = new ExportFrameParserStream((_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask);
        await truncated.WriteAsync(bytes.AsMemory(0, bytes.Length - 5), Ct);
        Assert.Equal("PART_TRUNCATED", Assert.Throws<ExportArtifactFormatException>(truncated.Complete).ReasonCode);
        await Assert.ThrowsAsync<ExportArtifactFormatException>(() => new ExportFrameWriter(new MemoryStream()).WriteAsync(new byte[1], Ct));
    }

    // ---------------------------------------------------------------- CSV (AC-C12-11)

    [Theory]
    [InlineData("=SUM(A1)")]
    [InlineData("+1")]
    [InlineData("-1")]
    [InlineData("@cmd")]
    [InlineData("\tx")]
    [InlineData("\rx")]
    [InlineData("\nx")]
    [InlineData("＝1")]
    [InlineData("＋1")]
    [InlineData("－1")]
    [InlineData("＠x")]
    public void EveryFormulaPrefixOfAStringCellIsNeutralized(string value)
    {
        Assert.Equal("\"'" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"", ExportCsv.StringCell(value));
    }

    [Fact]
    public void TypedCellsAreNeverPrefixedAndEveryCellIsQuotedWithCrlfRows()
    {
        Assert.Equal("\"-12.5\"", ExportCsv.TypedCell("-12.5"));
        Assert.Equal("\"plain \"\"quoted\"\"\"", ExportCsv.StringCell("plain \"quoted\""));
        Assert.Equal("\"a\",\"b\"\r\n", ExportCsv.Row(["\"a\"", "\"b\""]));
        Assert.Equal([0xEF, 0xBB, 0xBF], ExportCsv.ByteOrderMark.ToArray());
    }

    [Fact]
    public void DateTimeHeadersNameTheTimeZoneAndValuesAreInvariant()
    {
        var fields = new List<ExportManifestFieldV1>
        {
            new(Guid.CreateVersion7(), Guid.CreateVersion7(), "Inspected", "DateTime", "Internal"),
            new(Guid.CreateVersion7(), Guid.CreateVersion7(), "=Label", "String", "Internal"),
        };
        var header = Encoding.UTF8.GetString(new ExportCsvRenderer(fields, "America/Toronto").Header()[3..]);
        Assert.Contains("\"Inspected [America/Toronto]\"", header, StringComparison.Ordinal);
        Assert.Contains("\"'=Label\"", header, StringComparison.Ordinal); // a label is a string cell too
        var zone = ExportJson.Zone("America/Toronto");
        Assert.Equal("2026-07-01T08:00:00-04:00", ExportJson.DateTimeIn("2026-07-01T12:00:00Z", zone));
        Assert.Equal("2026-01-01T07:00:00-05:00", ExportJson.DateTimeIn("2026-01-01T12:00:00Z", zone));
        Assert.Equal(System.Text.Json.JsonValueKind.Number, ExportJson.TypedValue("Decimal", "1234.5600", zone).ValueKind);
        Assert.Equal("1234.5600", ExportJson.TypedValue("Decimal", "1234.5600", zone).GetRawText());
        Assert.Equal(System.Text.Json.JsonValueKind.True, ExportJson.TypedValue("Boolean", "true", zone).ValueKind);
        Assert.Throws<Application.Common.BusinessException>(() => ExportJson.Zone("Not/AZone"));
    }

    // ---------------------------------------------------------------- entry names (AC-C12-11)

    [Theory]
    [InlineData("../../etc/passwd", "etc_passwd")]
    [InlineData("..\\..\\boot.ini", "boot.ini")]
    [InlineData("C:report.pdf", "C_report.pdf")]
    [InlineData("CON", "file_CON")]
    [InlineData("com1.txt", "file_com1.txt")]
    [InlineData("a\u0000b‮c.pdf", "a_b_c.pdf")]
    [InlineData("..", "file")]
    [InlineData("", "file")]
    [InlineData("report∕x.pdf", "report_x.pdf")]
    public void DocumentFileNamesAreSanitizedIntoOneSafeSegment(string original, string expectedSuffix)
    {
        var sanitized = ExportEntryNames.SanitizeFileName(original);
        Assert.EndsWith(expectedSuffix, sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain('/', sanitized);
        Assert.DoesNotContain('\\', sanitized);
        Assert.DoesNotContain("..", sanitized, StringComparison.Ordinal);
        Assert.False(ExportEntryNames.IsUnsafeEntryName(ExportEntryNames.Document(Guid.CreateVersion7(), 1, original)));
    }

    [Fact]
    public void LongFileNamesAreBoundedKeepingTheExtensionAndUnsafeEntryNamesAreRecognized()
    {
        var sanitized = ExportEntryNames.SanitizeFileName(new string('x', 500) + ".pdf");
        Assert.True(sanitized.Length <= ExportEntryNames.MaximumFileNameLength);
        Assert.EndsWith(".pdf", sanitized, StringComparison.Ordinal);
        Assert.All(UnsafeNames, n => Assert.True(ExportEntryNames.IsUnsafeEntryName(n)));
    }

    // ---------------------------------------------------------------- stored ZIP

    [Fact]
    public async Task TheStoredZipIsDeterministicReadableAndRefusesBytesThatChangedBetweenPasses()
    {
        var a = "alpha"u8.ToArray();
        var b = RandomNumberGenerator.GetBytes(70_000);
        StoredZipEntry Entry(string name, byte[] data)
        {
            var crc = Crc32Accumulator.Create();
            crc.Append(data);
            return new StoredZipEntry(name, data.Length, crc.Value);
        }

        var entries = new[] { Entry("records/a.json", a), Entry("documents/x/1/b.bin", b) };
        async Task<byte[]> WriteAsync()
        {
            using var output = new MemoryStream();
            var zip = new StoredZipWriter(output, new DateTimeOffset(2026, 11, 29, 10, 30, 0, TimeSpan.Zero));
            foreach (var (entry, data) in entries.Zip(new[] { a, b }))
            {
                await zip.BeginEntryAsync(entry, Ct);
                await zip.WriteAsync(data, Ct);
                zip.EndEntry();
            }

            await zip.FinishAsync(Ct);
            return output.ToArray();
        }

        var first = await WriteAsync();
        Assert.Equal(first, await WriteAsync());
        Assert.Equal(StoredZipWriter.ComputeLength(entries), first.Length);
        using var archive = new ZipArchive(new MemoryStream(first), ZipArchiveMode.Read);
        Assert.Equal(["records/a.json", "documents/x/1/b.bin"], archive.Entries.Select(e => e.FullName));
        using (var read = archive.GetEntry("documents/x/1/b.bin")!.Open())
        using (var copy = new MemoryStream())
        {
            await read.CopyToAsync(copy, Ct);
            Assert.Equal(b, copy.ToArray());
        }

        var changed = new StoredZipWriter(new MemoryStream(), DateTimeOffset.UtcNow);
        await changed.BeginEntryAsync(entries[0], Ct);
        await changed.WriteAsync("ALPHA"u8.ToArray(), Ct);
        Assert.Equal("ZIP_ENTRY_CHANGED_BETWEEN_PASSES", Assert.Throws<ExportArtifactFormatException>(changed.EndEntry).ReasonCode);
        await Assert.ThrowsAsync<ExportArtifactFormatException>(() => new StoredZipWriter(new MemoryStream(), DateTimeOffset.UtcNow).BeginEntryAsync(new StoredZipEntry("../evil", 1, 0), Ct));
    }

    // ---------------------------------------------------------------- state machine, digests, options

    [Fact]
    public void TheStateMachineIsForwardOnlyAndFailedReturnsToGeneratingOnlyByRetry()
    {
        Assert.True(ExportJobStates.CanTransition(ExportJobStates.Admitted, ExportJobStates.Generating));
        Assert.True(ExportJobStates.CanTransition(ExportJobStates.Failed, ExportJobStates.Generating));
        Assert.True(ExportJobStates.CanTransition(ExportJobStates.Generating, ExportJobStates.Generating));
        foreach (var terminal in new[] { ExportJobStates.Cancelled, ExportJobStates.Invalidated, ExportJobStates.Expired })
        {
            Assert.All(ExportJobStates.All, to => Assert.False(ExportJobStates.CanTransition(terminal, to)));
        }

        Assert.False(ExportJobStates.CanTransition(ExportJobStates.Ready, ExportJobStates.Generating));
        Assert.False(ExportJobStates.CanTransition(ExportJobStates.Publishing, ExportJobStates.Generating));
        Assert.False(ExportJobStates.CanTransition(ExportJobStates.Failed, ExportJobStates.Ready));
        Assert.False(ExportJobStates.CanTransition(ExportJobStates.Admitted, ExportJobStates.Ready));
    }

    [Fact]
    public void TheDatabaseTriggerPermitsExactlyTheSameTransitions()
    {
        var migration = File.ReadAllText(Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "Migrations"), "*_BusinessC12ExportJobs.cs").Single());
        var start = migration.IndexOf("NOT IN (", StringComparison.Ordinal);
        var block = migration[start..migration.IndexOf("EXPORT_JOB_TRANSITION_REFUSED", start, StringComparison.Ordinal)];
        var pairs = System.Text.RegularExpressions.Regex.Matches(block, @"\('([A-Za-z]+)','([A-Za-z]+)'\)").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToHashSet();
        Assert.Equal(ExportJobStates.Transitions.ToHashSet(), pairs);
        Assert.Contains("EXPORT_JOB_IDENTITY_IMMUTABLE", migration, StringComparison.Ordinal);
        Assert.Contains("EXPORT_JOB_PART_TRANSITION_REFUSED", migration, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRecordSetDigestChangesWhenARowIsRemappedAddedOrRemoved()
    {
        var rows = Enumerable.Range(1, 3).Select(i => new ExportJobRecord { FormRecordId = Guid.CreateVersion7(), FormDefinitionId = Guid.CreateVersion7(), ExportedCommittedOperationId = Guid.CreateVersion7(), RecordSequenceNumber = i }).ToList();
        var digest = ExportJobLifecycle.RecordSetDigest(rows);
        Assert.Equal(ExportManifestSealV1.RecordSetDigest(rows.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.ExportedCommittedOperationId))), digest);
        Assert.NotEqual(digest, ExportJobLifecycle.RecordSetDigest(rows.Take(2)));
        var remapped = rows.Select(r => new ExportJobRecord { FormRecordId = r.FormRecordId, FormDefinitionId = r.FormDefinitionId, ExportedCommittedOperationId = r.ExportedCommittedOperationId }).ToList();
        remapped[0].FormDefinitionId = Guid.CreateVersion7();
        Assert.NotEqual(digest, ExportJobLifecycle.RecordSetDigest(remapped));
    }

    [Fact]
    public void BoundsAreValidatedAtStartupAndNeverLargerThanTheDefaults()
    {
        new ExportOptions().Validate();
        Assert.Throws<InvalidOperationException>(() => new ExportOptions { MaximumRecords = 501 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new ExportOptions { MaximumOpenJobsPerUser = 4 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new ExportOptions { StepRecordLimit = 26 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new ExportOptions { TrustedSealKeyFingerprints = ["NOT-HEX"] }.Validate());
    }

    /// <summary>C12 review finding 12: outside Development/Testing the business host needs its own trusted seal fingerprints to start.</summary>
    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    [InlineData("")]
    public void OutsideDevelopmentAndTestingTheTrustedSealFingerprintsAreRequired(string environment)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new ExportOptions().ValidateEnvironment(environment));
        Assert.Contains("TrustedSealKeyFingerprints", refused.Message, StringComparison.Ordinal);
        new ExportOptions { TrustedSealKeyFingerprints = [new string('0', 64)] }.ValidateEnvironment(environment);
        new ExportOptions().ValidateEnvironment("Development");
        new ExportOptions().ValidateEnvironment("Testing");

        // The API applies the rule at startup (outside OpenAPI document generation).
        var program = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "backend", "EnterpriseForms.Api", "Program.cs"));
        Assert.Contains("Exports.ExportOptions()).ValidateEnvironment(builder.Environment.EnvironmentName);", program, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "EnterpriseForms.All.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
