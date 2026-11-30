using System.Security.Cryptography;
using System.Text;
using Azure;
using AuthorizationAuthority.Application.Features.Content;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.FormRecords.Encryption;
using EnterpriseForms.Application.Features.FormRecords.Integrity;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Infrastructure.Features.Documents;
using EnterpriseForms.Infrastructure.Features.Documents.EnvelopeV2;
using EnterpriseForms.Infrastructure.Features.Exports;
using EnterpriseForms.Infrastructure.Features.FormRecords;
using EnterpriseForms.Infrastructure.Features.Imports;
using EnterpriseForms.Integrity.Canonical;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13 WP2 (WP-0 §2 invariant 8, §3.3, §3.8 "Missing staged import parts", §3.9, review 2 m5): the import staging cipher (Envelope v2
/// sibling construction, magic <c>EFI2</c>, AAD domain <c>EnterpriseForms/ImportStaging/v1</c> with the object kind, key commitment, fresh
/// key per object, <c>import-staging</c> purpose), the duplicate-ledger MAC key wrap (<c>import-duplicate-mac</c>), key-purpose separation
/// and the DOC-MO1 classification of a confirmed missing staged import object.
/// </summary>
public sealed class C13ImportStagingCipherTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly Guid Organization = Guid.CreateVersion7();
    private static readonly Guid OtherOrganization = Guid.CreateVersion7();
    private static readonly Guid Job = Guid.CreateVersion7();
    private static readonly byte[] Kek = RandomNumberGenerator.GetBytes(32);

    private static LocalDevelopmentKeyProvider Keys() => new(Options.Create(new EncryptionOptions
    {
        KeyProvider = EncryptionOptions.LocalDevelopmentProviderName,
        LocalDevelopmentKekBase64 = Convert.ToBase64String(Kek),
        LocalDevelopmentKeyReference = "local-dev-kek-v1",
    }));

    private static ImportStagingCipher Cipher() => new(Keys());

    private static ImportObjectIdentity Identity(string kind = ImportObjectKinds.SourcePart, int sequence = 3, Guid? organization = null, Guid? job = null, Guid? attempt = null) =>
        new(organization ?? Organization, job ?? Job, kind, sequence, attempt ?? Guid.CreateVersion7());

    private static byte[] Plaintext(int length) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Confidential import row, Avery Synthetic; ", (length / 42) + 1)))[..length];

    private static Task<byte[]> OpenAsync(ImportStagingCipher cipher, ImportSealedObject sealedObject, ImportObjectIdentity identity, byte[]? ciphertext = null, string? reference = null, byte[]? wrapped = null) =>
        cipher.OpenAsync(identity, ciphertext ?? sealedObject.Ciphertext, reference ?? sealedObject.EncryptionKeyReference, wrapped ?? sealedObject.WrappedDataKey, Ct);

    private static async Task<string> RefusalAsync(Func<Task> action) => (await Assert.ThrowsAsync<ImportStagingAuthenticationException>(action)).ReasonCode;

    // ---------------------------------------------------------------- round trips

    [Theory]
    [InlineData(ImportObjectKinds.SourcePart, 0)]
    [InlineData(ImportObjectKinds.SourcePart, 41)]
    [InlineData(ImportObjectKinds.DryRunReport, 0)]
    [InlineData(ImportObjectKinds.ExecutionReport, 0)]
    [InlineData(ImportObjectKinds.JobSeed, 0)]
    public async Task EveryObjectKindRoundTripsUnderTheImportStagingPurposeAndTheStoredBytesAreCiphertextOnly(string kind, int sequence)
    {
        var cipher = Cipher();
        var plaintext = kind == ImportObjectKinds.JobSeed ? RandomNumberGenerator.GetBytes(32) : Plaintext(200_000);
        var identity = Identity(kind, sequence);

        var sealedObject = await cipher.SealAsync(identity, plaintext, Ct);

        Assert.Equal(plaintext, await OpenAsync(cipher, sealedObject, identity));
        Assert.Equal($"localdev:{Organization:D}:import-staging:1", sealedObject.EncryptionKeyReference);
        Assert.Equal("EFI2"u8.ToArray(), sealedObject.Ciphertext[..4]);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(sealedObject.Ciphertext)), sealedObject.CiphertextSha256Hex);
        Assert.Equal(60, sealedObject.WrappedDataKey.Length);
        if (kind != ImportObjectKinds.JobSeed)
        {
            Assert.Equal(-1, sealedObject.Ciphertext.AsSpan().IndexOf("Confidential import row"u8));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1024 * 1024)] // exactly one segment
    [InlineData((1024 * 1024) + 1)] // a second, one-byte segment
    [InlineData((3 * 1024 * 1024) + 12_345)] // several segments (a 4 MiB part is the largest source part)
    public async Task EmptyAndMultiSegmentObjectsRoundTripWithTheCanonicalSegmentLayout(int length)
    {
        var cipher = Cipher();
        var plaintext = Plaintext(length);
        var identity = Identity();

        var sealedObject = await cipher.SealAsync(identity, plaintext, Ct);

        Assert.Equal(plaintext, await OpenAsync(cipher, sealedObject, identity));
        var segments = Math.Max(1, (length + (1024 * 1024) - 1) / (1024 * 1024));
        Assert.Equal(HeaderLength(sealedObject, identity) + (segments * 20) + length, sealedObject.Ciphertext.Length);
    }

    [Fact]
    public async Task EverySealUsesAFreshDataKeyAndNonce()
    {
        var cipher = Cipher();
        var identity = Identity();
        var plaintext = Plaintext(5_000);

        var first = await cipher.SealAsync(identity, plaintext, Ct);
        var second = await cipher.SealAsync(identity, plaintext, Ct);

        Assert.NotEqual(first.WrappedDataKey, second.WrappedDataKey);
        Assert.NotEqual(first.CiphertextSha256Hex, second.CiphertextSha256Hex);
    }

    // ---------------------------------------------------------------- identity binding (organization, job, kind, sequence, attempt)

    [Theory]
    [InlineData("kind-report")]
    [InlineData("kind-seed")]
    [InlineData("sequence")]
    [InlineData("attempt")]
    [InlineData("job")]
    [InlineData("organization")]
    public async Task OpeningUnderAnyOtherIdentityElementIsRefused(string element)
    {
        var cipher = Cipher();
        var identity = Identity();
        var sealedObject = await cipher.SealAsync(identity, Plaintext(3_000), Ct);
        var other = element switch
        {
            "kind-report" => identity with { ObjectKind = ImportObjectKinds.DryRunReport },
            "kind-seed" => identity with { ObjectKind = ImportObjectKinds.JobSeed },
            "sequence" => identity with { Sequence = identity.Sequence + 1 },
            "attempt" => identity with { AttemptId = Guid.CreateVersion7() },
            "job" => identity with { ImportJobId = Guid.CreateVersion7() },
            _ => identity with { OrganizationId = OtherOrganization },
        };

        // Another organization: its reference must name that organization, so the stored reference is refused as a key mismatch.
        var expected = element == "organization" ? ImportStagingCipher.KeyMismatch : ImportStagingCipher.IdentityMismatch;
        Assert.Equal(expected, await RefusalAsync(() => OpenAsync(cipher, sealedObject, other)));
        if (element == "organization")
        {
            var relabelled = sealedObject.EncryptionKeyReference.Replace(Organization.ToString("D"), OtherOrganization.ToString("D"), StringComparison.Ordinal);
            Assert.Equal(ImportStagingCipher.IdentityMismatch, await RefusalAsync(() => OpenAsync(cipher, sealedObject, other, reference: relabelled)));
        }
    }

    [Fact]
    public async Task ASealedSeedASourcePartAndAReportOfTheSameJobNeverSubstituteForOneAnother()
    {
        var cipher = Cipher();
        var attempt = Guid.CreateVersion7();
        var objects = new Dictionary<string, (ImportObjectIdentity Identity, ImportSealedObject Sealed)>();
        foreach (var kind in ImportObjectKinds.All)
        {
            var identity = Identity(kind, sequence: 0, attempt: attempt);
            objects[kind] = (identity, await cipher.SealAsync(identity, Plaintext(64), Ct));
        }

        foreach (var (kind, (identity, _)) in objects)
        {
            foreach (var (otherKind, (_, otherSealed)) in objects.Where(o => o.Key != kind))
            {
                Assert.Equal(ImportStagingCipher.IdentityMismatch, await RefusalAsync(() => OpenAsync(cipher, otherSealed, identity)));
            }
        }
    }

    [Fact]
    public async Task AnInvalidIdentityIsRefusedOnSealAndOnOpen()
    {
        var cipher = Cipher();
        var valid = Identity();
        var sealedObject = await cipher.SealAsync(valid, Plaintext(10), Ct);
        ImportObjectIdentity[] invalid =
        [
            valid with { OrganizationId = Guid.Empty },
            valid with { ImportJobId = Guid.Empty },
            valid with { ObjectKind = "Archive" },
            valid with { ObjectKind = "sourcepart" },
            valid with { Sequence = -1 },
            valid with { AttemptId = Guid.NewGuid() }, // UUIDv4, not v7
        ];
        foreach (var identity in invalid)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => cipher.SealAsync(identity, Plaintext(10), Ct));
            Assert.Equal(ImportStagingCipher.IdentityMismatch, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity)));
        }
    }

    // ---------------------------------------------------------------- tamper, truncation, substitution

    [Fact]
    public async Task ATamperedCiphertextByteFailsAuthentication()
    {
        var cipher = Cipher();
        var identity = Identity();
        var sealedObject = await cipher.SealAsync(identity, Plaintext(2 * 1024 * 1024), Ct);
        foreach (var offset in new[] { HeaderLength(sealedObject, identity) + 4, sealedObject.Ciphertext.Length - 1, sealedObject.Ciphertext.Length - 100 })
        {
            var tampered = (byte[])sealedObject.Ciphertext.Clone();
            tampered[offset] ^= 0x01;
            Assert.Equal(ImportStagingCipher.AuthenticationFailed, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, ciphertext: tampered)));
        }
    }

    [Fact]
    public async Task ATamperedHeaderIsRefusedBeforeAnySegment()
    {
        var cipher = Cipher();
        var identity = Identity();
        var sealedObject = await cipher.SealAsync(identity, Plaintext(1_000), Ct);
        var h0Length = HeaderPrefixLength(sealedObject);

        // H0 (magic, organization, purpose token, reference, attempt) and the context identity: identity mismatch.
        foreach (var offset in new[] { 0, 10, 30, h0Length - 1, h0Length + 32 + 5, h0Length + 32 + 40 })
        {
            var tampered = (byte[])sealedObject.Ciphertext.Clone();
            tampered[offset] ^= 0x01;
            Assert.Equal(ImportStagingCipher.IdentityMismatch, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, ciphertext: tampered)));
        }

        // The key commitment: the unwrapped key does not commit to the header.
        var commitment = (byte[])sealedObject.Ciphertext.Clone();
        commitment[h0Length + 3] ^= 0x01;
        Assert.Equal(ImportStagingCipher.KeyMismatch, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, ciphertext: commitment)));

        // The nonce prefix (end of the context) changes the derived key: authentication fails.
        var nonce = (byte[])sealedObject.Ciphertext.Clone();
        nonce[HeaderLength(sealedObject, identity) - 1] ^= 0x01;
        Assert.Equal(ImportStagingCipher.AuthenticationFailed, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, ciphertext: nonce)));
    }

    [Fact]
    public async Task ATruncatedOrExtendedObjectIsRefused()
    {
        var cipher = Cipher();
        var identity = Identity();
        var sealedObject = await cipher.SealAsync(identity, Plaintext((2 * 1024 * 1024) + 500), Ct);
        var bytes = sealedObject.Ciphertext;
        var lastSegment = 4 + 500 + 16;

        // A truncated last segment, a dropped last segment (the previous one was not final), the header alone, trailing bytes.
        Assert.Equal(ImportStagingCipher.Malformed, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, ciphertext: bytes[..^1])));
        Assert.Equal(ImportStagingCipher.AuthenticationFailed, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, ciphertext: bytes[..^lastSegment])));
        Assert.Equal(ImportStagingCipher.Malformed, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, ciphertext: bytes[..HeaderLength(sealedObject, identity)])));
        Assert.Equal(ImportStagingCipher.IdentityMismatch, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, ciphertext: bytes[..20])));
        Assert.Equal(ImportStagingCipher.Malformed, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, ciphertext: [.. bytes, 0, 0, 0, 0])));
    }

    [Fact]
    public async Task TheWrappedKeyOfAnotherObjectDoesNotOpenThisOne()
    {
        var cipher = Cipher();
        var identity = Identity();
        var sealedObject = await cipher.SealAsync(identity, Plaintext(1_000), Ct);
        var other = await cipher.SealAsync(Identity(sequence: 4), Plaintext(1_000), Ct);

        Assert.Equal(ImportStagingCipher.KeyMismatch, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, wrapped: other.WrappedDataKey)));
        var flipped = (byte[])sealedObject.WrappedDataKey.Clone();
        flipped[20] ^= 0x01;
        Assert.Equal(ImportStagingCipher.KeyMismatch, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, wrapped: flipped)));
        Assert.Equal(ImportStagingCipher.Malformed, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, wrapped: sealedObject.WrappedDataKey[..59])));
    }

    // ---------------------------------------------------------------- key-purpose separation

    [Fact]
    public async Task ASeedWrappedUnderTheExportArtifactOrDocumentPurposeCannotOpenAnImportObject()
    {
        var keys = Keys();
        var cipher = new ImportStagingCipher(keys);
        var identity = Identity();
        var sealedObject = await cipher.SealAsync(identity, Plaintext(1_000), Ct);
        var seed = await keys.UnwrapDataKeyAsync(new DataKeyScope(Organization, EncryptionKeyPurpose.ImportStaging), sealedObject.EncryptionKeyReference, sealedObject.WrappedDataKey, Ct);

        foreach (var purpose in new[] { EncryptionKeyPurpose.ExportArtifact, EncryptionKeyPurpose.Document, EncryptionKeyPurpose.FieldValue, EncryptionKeyPurpose.IdempotencyProtection, EncryptionKeyPurpose.ImportDuplicateMac })
        {
            // The same seed wrapped under another purpose: its own reference is refused, and relabelled as import-staging it does not unwrap.
            var foreign = await keys.WrapDataKeyAsync(new DataKeyScope(Organization, purpose), seed, Ct);
            Assert.Contains(":" + purpose.Token + ":", foreign.KeyReference, StringComparison.Ordinal);
            Assert.Equal(ImportStagingCipher.KeyMismatch, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, reference: foreign.KeyReference, wrapped: foreign.WrappedKeyBytes)));
            Assert.Equal(ImportStagingCipher.KeyMismatch, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, wrapped: foreign.WrappedKeyBytes)));
        }

        // The legacy development reference (which resolves for every purpose in the provider) is never accepted for an import object.
        Assert.Equal(ImportStagingCipher.KeyMismatch, await RefusalAsync(() => OpenAsync(cipher, sealedObject, identity, reference: "local-dev-kek-v1")));
        CryptographicOperations.ZeroMemory(seed);
    }

    [Fact]
    public async Task AnExportPartCannotBeOpenedAsAnImportObjectAndAnImportObjectCannotBeOpenedAsAnExportPart()
    {
        var keys = Keys();
        var imports = new ImportStagingCipher(keys);
        var exports = new ExportArtifactCipher(keys);
        var attempt = Guid.CreateVersion7();
        var exportIdentity = new EnterpriseForms.Application.Features.Exports.Ports.ExportPartIdentity(Organization, Job, 1, attempt, true);
        await using var encryptor = await exports.BeginPartAsync(exportIdentity, Ct);
        await encryptor.Plaintext.WriteAsync(Plaintext(100), Ct);
        var part = await encryptor.CompleteAsync(Ct);
        var importIdentity = Identity(sequence: 1, attempt: attempt);
        var importObject = await imports.SealAsync(importIdentity, Plaintext(100), Ct);

        Assert.Equal(ImportStagingCipher.KeyMismatch, await RefusalAsync(() => imports.OpenAsync(importIdentity, part.Ciphertext, part.EncryptionKeyReference, part.WrappedDataKey, Ct)));
        Assert.Equal(ImportStagingCipher.IdentityMismatch, await RefusalAsync(() => imports.OpenAsync(importIdentity, part.Ciphertext, importObject.EncryptionKeyReference, importObject.WrappedDataKey, Ct)));
        var exportRefusal = await Assert.ThrowsAsync<EnterpriseForms.Application.Features.Exports.Ports.ExportPartAuthenticationException>(() =>
            exports.DecryptPartAsync(new MemoryStream(importObject.Ciphertext), new MemoryStream(), exportIdentity, importObject.EncryptionKeyReference, importObject.WrappedDataKey, Ct));
        Assert.Equal("PART_MALFORMED", exportRefusal.ReasonCode);
    }

    [Fact]
    public async Task TheDuplicateMacKeyRoundTripsAndIsSeparateFromTheStagingKey()
    {
        var keys = Keys();
        var cipher = new ImportStagingCipher(keys);
        var macKey = RandomNumberGenerator.GetBytes(32);

        var wrapped = await cipher.WrapDuplicateMacKeyAsync(Organization, macKey, Ct);

        Assert.Equal($"localdev:{Organization:D}:import-duplicate-mac:1", wrapped.KeyReference);
        Assert.Equal(macKey, await cipher.UnwrapDuplicateMacKeyAsync(Organization, wrapped.KeyReference, wrapped.WrappedKeyBytes, Ct));
        Assert.Equal(-1, wrapped.WrappedKeyBytes.AsSpan().IndexOf(macKey));

        // Not an import-staging key: the provider refuses the purpose, and relabelled bytes do not authenticate.
        await Assert.ThrowsAnyAsync<CryptographicException>(() => keys.UnwrapDataKeyAsync(new DataKeyScope(Organization, EncryptionKeyPurpose.ImportStaging), wrapped.KeyReference, wrapped.WrappedKeyBytes, Ct));
        await Assert.ThrowsAnyAsync<CryptographicException>(() => keys.UnwrapDataKeyAsync(new DataKeyScope(Organization, EncryptionKeyPurpose.ImportStaging), $"localdev:{Organization:D}:import-staging:1", wrapped.WrappedKeyBytes, Ct));

        // The import staging object's wrapped seed is not a MAC key, another organization's MAC key is refused, and so is the legacy reference.
        var sealedObject = await cipher.SealAsync(Identity(), Plaintext(10), Ct);
        Assert.Equal(ImportStagingCipher.KeyMismatch, await RefusalAsync(() => cipher.UnwrapDuplicateMacKeyAsync(Organization, sealedObject.EncryptionKeyReference, sealedObject.WrappedDataKey, Ct)));
        Assert.Equal(ImportStagingCipher.KeyMismatch, await RefusalAsync(() => cipher.UnwrapDuplicateMacKeyAsync(Organization, wrapped.KeyReference.Replace("import-duplicate-mac", "import-staging", StringComparison.Ordinal), wrapped.WrappedKeyBytes, Ct)));
        Assert.Equal(ImportStagingCipher.KeyMismatch, await RefusalAsync(() => cipher.UnwrapDuplicateMacKeyAsync(OtherOrganization, wrapped.KeyReference, wrapped.WrappedKeyBytes, Ct)));
        Assert.Equal(ImportStagingCipher.KeyMismatch, await RefusalAsync(() => cipher.UnwrapDuplicateMacKeyAsync(Organization, "local-dev-kek-v1", wrapped.WrappedKeyBytes, Ct)));

        // Only 256-bit keys are wrapped.
        await Assert.ThrowsAsync<ArgumentException>(() => cipher.WrapDuplicateMacKeyAsync(Organization, RandomNumberGenerator.GetBytes(16), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => cipher.WrapDuplicateMacKeyAsync(Organization, RandomNumberGenerator.GetBytes(64), Ct));
    }

    [Fact]
    public void TheImportPurposesArePinnedDistinctAndNamedAsDesigned()
    {
        Assert.Equal(("ImportStaging", "import-staging"), (EncryptionKeyPurpose.ImportStaging.Name, EncryptionKeyPurpose.ImportStaging.Token));
        Assert.Equal(("ImportDuplicateMac", "import-duplicate-mac"), (EncryptionKeyPurpose.ImportDuplicateMac.Name, EncryptionKeyPurpose.ImportDuplicateMac.Token));
        Assert.Contains(EncryptionKeyPurpose.ImportStaging, EncryptionKeyPurpose.All);
        Assert.Contains(EncryptionKeyPurpose.ImportDuplicateMac, EncryptionKeyPurpose.All);
        Assert.Equal(7, EncryptionKeyPurpose.All.Count);
        Assert.Equal(EncryptionKeyPurpose.All.Count, EncryptionKeyPurpose.All.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(EncryptionKeyPurpose.All.Count, EncryptionKeyPurpose.All.Select(p => p.Token).Distinct(StringComparer.Ordinal).Count());
        Assert.All(EncryptionKeyPurpose.All, p => Assert.True(p.Token.Length <= EnvelopeV2Format.MaximumPurposeLength && p.Token.All(EnvelopeV2Format.IsPurposeChar)));
    }

    [Fact]
    public async Task TheDistinctPurposeKeysOfTheProviderNeverOpenEachOthersWraps()
    {
        var keys = Keys();
        var dek = RandomNumberGenerator.GetBytes(32);
        var staging = await keys.WrapDataKeyAsync(new DataKeyScope(Organization, EncryptionKeyPurpose.ImportStaging), dek, Ct);
        var mac = await keys.WrapDataKeyAsync(new DataKeyScope(Organization, EncryptionKeyPurpose.ImportDuplicateMac), dek, Ct);
        Assert.NotEqual(staging.KeyReference, mac.KeyReference);
        foreach (var other in EncryptionKeyPurpose.All.Where(p => p != EncryptionKeyPurpose.ImportStaging))
        {
            await Assert.ThrowsAnyAsync<CryptographicException>(() => keys.UnwrapDataKeyAsync(new DataKeyScope(Organization, other), staging.KeyReference, staging.WrappedKeyBytes, Ct));
            await Assert.ThrowsAnyAsync<CryptographicException>(() => keys.UnwrapDataKeyAsync(new DataKeyScope(Organization, other), LocalDevelopmentKeyProvider.ScopedReference(new DataKeyScope(Organization, other), 1), staging.WrappedKeyBytes, Ct));
        }

        foreach (var other in EncryptionKeyPurpose.All.Where(p => p != EncryptionKeyPurpose.ImportDuplicateMac))
        {
            await Assert.ThrowsAnyAsync<CryptographicException>(() => keys.UnwrapDataKeyAsync(new DataKeyScope(Organization, other), LocalDevelopmentKeyProvider.ScopedReference(new DataKeyScope(Organization, other), 1), mac.WrappedKeyBytes, Ct));
        }
    }

    [Fact]
    public async Task TheImportPurposesAreNotContentPurposesOfTheFieldDocumentOrSelfSealedPathsOrTheAuthority()
    {
        // No Envelope v2 payload kind maps to an import purpose, and the field envelope refuses them.
        Assert.All(Enum.GetValues<EnvelopeV2PayloadKind>(), kind => Assert.DoesNotContain(EnvelopeV2Format.PurposeOf(kind), new[] { EncryptionKeyPurpose.ImportStaging, EncryptionKeyPurpose.ImportDuplicateMac }));
        Assert.Throws<ArgumentException>(() => EnvelopeV2Format.FieldKindOf(EncryptionKeyPurpose.ImportStaging));
        Assert.Throws<ArgumentException>(() => EnvelopeV2Format.FieldKindOf(EncryptionKeyPurpose.ImportDuplicateMac));
        foreach (var kind in Enum.GetValues<EnvelopeV2PayloadKind>())
        {
            Assert.Throws<EnvelopeV2Exception>(() => EnvelopeV2HeaderPrefix.Create(kind, EnvelopeV2WrapAlgorithm.LocalKeyringAes256Gcm, Organization, $"localdev:{Organization:D}:import-staging:1", Guid.CreateVersion7()));
        }

        // The v1 field service (field values, self-sealed responses, the idempotency fingerprint) seals and opens neither purpose.
        var fields = new AesGcmFieldEncryptionService(Keys());
        var context = new FieldEncryptionContext(Organization, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "String");
        await Assert.ThrowsAsync<ArgumentException>(() => fields.EncryptAsync(context, "x", EncryptionKeyPurpose.ImportStaging, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => fields.EncryptAsync(context, "x", EncryptionKeyPurpose.ImportDuplicateMac, Ct));
        var value = await fields.EncryptAsync(context, "x", EncryptionKeyPurpose.FieldValue, Ct);
        await Assert.ThrowsAsync<ArgumentException>(() => fields.DecryptAsync(value, EncryptionKeyPurpose.ImportStaging, Ct));

        // The Authority refuses a content row whose key reference names an import purpose (it accepts only field-value and document).
        foreach (var token in new[] { "import-staging", "import-duplicate-mac" })
        {
            value.EncryptionKeyReference = $"localdev:{Organization:D}:{token}:1";
            value.ContentChangeOperationId = Guid.CreateVersion7();
            value.RowRevision = 1;
            value.RowSignatureSchemaVersion = BusinessSignedSchemas.FieldEncryptedValuesV1.SchemaVersion;
            Assert.Equal(EnvelopeRules.Reasons.KeyReferencePurpose, EnvelopeRules.Validate(RowCanonicalDecoder.Decode(BusinessSignedSchemas.Encode(value, 1))));
        }
    }

    // ---------------------------------------------------------------- DOC-MO1 for imports/ (§3.8 "Missing staged import parts")

    [Theory]
    [InlineData("imports/0199a2b3-c4d5-7e6f-8123-456789abcdef/parts/3")]
    [InlineData("imports/x")]
    public void AConfirmedMissingStagedImportObjectIsAnIntegrityFailure(string objectKey)
    {
        var classified = AzureBlobFileStorageProvider.ClassifyReadFailure(StorageArea.Staging, objectKey, new RequestFailedException(404, "gone", "BlobNotFound", null));
        var missing = Assert.IsType<StoredObjectMissingException>(classified);
        Assert.Equal(StorageArea.Staging, missing.Area);
        Assert.False(classified is IOException);
    }

    [Theory]
    [InlineData("uploads/0199a2b3/chunk", 404, "BlobNotFound")] // an ordinary staged upload keeps the existing pre-commit handling
    [InlineData("Imports/x", 404, "BlobNotFound")] // the prefix is exact (case-sensitive)
    [InlineData("staging/imports/x", 404, "BlobNotFound")]
    [InlineData("imports", 404, "BlobNotFound")]
    [InlineData("imports/x", 404, "ContainerNotFound")] // deployment fault, not missing bytes
    [InlineData("imports/x", 503, "ServerBusy")] // transient: the job pauses retryably
    [InlineData("imports/x", 403, "AuthorizationFailure")]
    public void EveryOtherStagingMissStaysAFailClosedIOException(string objectKey, int status, string code)
    {
        var classified = AzureBlobFileStorageProvider.ClassifyReadFailure(StorageArea.Staging, objectKey, new RequestFailedException(status, "failure", code, null));
        Assert.IsType<IOException>(classified);
    }

    [Fact]
    public async Task TheExportFakeStorageClassifiesStagedImportObjectsAsTheRealProviderDoes()
    {
        var storage = new C12ExportWorld.MemoryStorage();
        await Assert.ThrowsAsync<StoredObjectMissingException>(() => storage.OpenReadAsync(StorageArea.Staging, "imports/x/parts/1", Ct));
        await Assert.ThrowsAsync<IOException>(() => storage.OpenReadAsync(StorageArea.Staging, "uploads/x", Ct));
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Length of H0: magic, version and algorithm bytes (10), organization (16), the u8-prefixed purpose token, the u16-prefixed reference, the attempt id (16).</summary>
    private static int HeaderPrefixLength(ImportSealedObject sealedObject) => 10 + 16 + 1 + "import-staging".Length + 2 + sealedObject.EncryptionKeyReference.Length + 16;

    /// <summary>Length of H0 ‖ commitment ‖ C_imp.</summary>
    private static int HeaderLength(ImportSealedObject sealedObject, ImportObjectIdentity identity) =>
        HeaderPrefixLength(sealedObject) + 32 + 1 + ImportStagingEnvelopeV2.Domain.Length + 16 + 1 + identity.ObjectKind.Length + 4 + 16 + 4 + 8;
}
