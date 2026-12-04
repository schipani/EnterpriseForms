using System.Security.Cryptography;
using System.Text;
using EnterpriseForms.Integrity;
using EnterpriseForms.Integrity.Exports;
using Xunit;

namespace EnterpriseForms.Integrity.Tests;

/// <summary>
/// C14 (OD-C14-8 A, AC-C14-13): <c>manifest.json</c> schema 2 records the source-label language of every exported form version and field.
/// Schema 1 (C12) manifests keep exactly their bytes (pinned vector) and still verify; the reader refuses any mixture of the two and any
/// other version. A recipient checks <c>manifestSha256</c> over the exact bytes, so byte stability is what keeps old seals valid.
/// </summary>
public sealed class ExportManifestSchemaVersionTests
{
    private const string Job = "0199a2b3-c4d5-7e6f-8123-000000000001";
    private const string Org = "0199a2b3-c4d5-7e6f-8123-000000000002";
    private const string User = "0199a2b3-c4d5-7e6f-8123-000000000003";
    private const string Auth = "0199a2b3-c4d5-7e6f-8123-000000000004";
    private const string Field = "0199a2b3-c4d5-7e6f-8123-000000000005";
    private const string Form = "0199a2b3-c4d5-7e6f-8123-000000000006";
    private const string Record = "0199a2b3-c4d5-7e6f-8123-000000000007";
    private const string Version = "0199a2b3-c4d5-7e6f-8123-000000000008";
    private const string Operation = "0199a2b3-c4d5-7e6f-8123-000000000009";
    private const string Item = "0199a2b3-c4d5-7e6f-8123-00000000000a";
    private static readonly string Digest = new('a', 64);

    /// <summary>A C12 (schema 1) manifest exactly as the C12 writer produced it.</summary>
    private static readonly string V1Vector =
        "{\"schemaVersion\":1,\"exportJobId\":\"" + Job + "\",\"organizationId\":\"" + Org + "\",\"intent\":\"AuthorizedProjection\",\"format\":\"JsonArchive\"," +
        "\"createdOn\":\"2026-11-30T12:00:00+00:00\",\"requestedByUserId\":\"" + User + "\",\"exportAuthorizationId\":\"" + Auth + "\",\"recordSetDigest\":\"" + Digest + "\"," +
        "\"authorizationRevision\":7,\"valueConventions\":{\"valueFormat\":\"Invariant\",\"dateTimeTimeZone\":\"America/Toronto\"}," +
        "\"identityMapping\":{\"identifierScope\":\"OrganizationLocalAuthority\",\"reimportRequiresIdentityMapping\":true}," +
        "\"fields\":[{\"fieldDefinitionId\":\"" + Field + "\",\"formDefinitionId\":\"" + Form + "\",\"fieldLabel\":\"Given name\",\"fieldDataType\":\"String\",\"fieldClassification\":\"Internal\"}]," +
        "\"records\":[{\"formRecordId\":\"" + Record + "\",\"formDefinitionId\":\"" + Form + "\",\"formVersionId\":\"" + Version + "\",\"contentRevision\":3,\"committedOperationId\":\"" + Operation + "\"," +
        "\"merkleRoot\":null,\"leafCount\":null,\"items\":[{\"itemKind\":\"FieldValue\",\"itemId\":\"" + Item + "\",\"fieldDefinitionId\":\"" + Field + "\",\"formRecordGroupId\":null}]," +
        "\"documents\":[],\"childFormRecordIds\":[]}],\"documents\":[],\"entries\":[{\"entryName\":\"records/" + Record + ".json\",\"sha256\":\"" + Digest + "\",\"byteLength\":42}]," +
        "\"lossy\":false,\"csvContentSha256\":null}";

    private static readonly string V2Vector = V1Vector
        .Replace("\"schemaVersion\":1", "\"schemaVersion\":2", StringComparison.Ordinal)
        .Replace("\"fieldClassification\":\"Internal\"}", "\"fieldClassification\":\"Internal\",\"labelLanguage\":\"fr\"}", StringComparison.Ordinal)
        .Replace("\"csvContentSha256\":null}", "\"csvContentSha256\":null,\"formVersions\":[{\"formDefinitionId\":\"" + Form + "\",\"formVersionId\":\"" + Version + "\",\"labelLanguage\":\"fr\"}]}", StringComparison.Ordinal);

    private static byte[] Bytes(string json) => Encoding.UTF8.GetBytes(json);

    [Fact]
    public void ASchema1ManifestKeepsExactlyItsBytesAndItsSha256()
    {
        var parsed = ExportManifestJsonV1.Parse(Bytes(V1Vector));
        Assert.Equal(1, parsed.SchemaVersion);
        Assert.Null(parsed.FormVersions);
        Assert.Null(parsed.Fields[0].LabelLanguage);
        Assert.Equal(V1Vector, Encoding.UTF8.GetString(ExportManifestJsonV1.Serialize(parsed)));
        // The seal's manifestSha256 is over these exact bytes: unchanged bytes keep every C12 seal verifiable.
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Bytes(V1Vector))), Convert.ToHexStringLower(SHA256.HashData(ExportManifestJsonV1.Serialize(parsed))));
    }

    [Fact]
    public void ASchema1ManifestBuiltByTheCurrentLibraryHasTheC12Bytes()
    {
        var parsed = ExportManifestJsonV1.Parse(Bytes(V1Vector));
        var rebuilt = parsed with { Fields = [.. parsed.Fields.Select(f => f with { })] };
        Assert.Equal(V1Vector, Encoding.UTF8.GetString(ExportManifestJsonV1.Serialize(rebuilt)));
    }

    [Fact]
    public void ASchema2ManifestRecordsTheLabelLanguagesAndRoundTripsExactly()
    {
        var parsed = ExportManifestJsonV1.Parse(Bytes(V2Vector));
        Assert.Equal(ExportManifestJsonV1.SchemaVersion2, parsed.SchemaVersion);
        Assert.Equal("fr", Assert.Single(parsed.FormVersions!).LabelLanguage);
        Assert.Equal("fr", parsed.Fields[0].LabelLanguage);
        Assert.Equal(V2Vector, Encoding.UTF8.GetString(ExportManifestJsonV1.Serialize(parsed)));
        Assert.Equal(ExportManifestJsonV1.SchemaVersion2, ExportManifestJsonV1.CurrentSchemaVersion);
    }

    public static TheoryData<string, string> Refused => new()
    {
        { "schema 1 with formVersions", V2Vector.Replace("\"schemaVersion\":2", "\"schemaVersion\":1", StringComparison.Ordinal) },
        { "schema 1 with a field label language", V1Vector.Replace("\"fieldClassification\":\"Internal\"}", "\"fieldClassification\":\"Internal\",\"labelLanguage\":\"en\"}", StringComparison.Ordinal) },
        { "schema 2 without formVersions", V1Vector.Replace("\"schemaVersion\":1", "\"schemaVersion\":2", StringComparison.Ordinal).Replace("\"fieldClassification\":\"Internal\"}", "\"fieldClassification\":\"Internal\",\"labelLanguage\":\"fr\"}", StringComparison.Ordinal) },
        { "schema 2 field without a label language", V2Vector.Replace(",\"labelLanguage\":\"fr\"}],\"records\"", "}],\"records\"", StringComparison.Ordinal) },
        { "schema 2 with an invalid language tag", V2Vector.Replace("\"labelLanguage\":\"fr\"}]}", "\"labelLanguage\":\"French\"}]}", StringComparison.Ordinal) },
        { "schema 2 with a version no record has", V2Vector.Replace("\"formVersionId\":\"" + Version + "\",\"labelLanguage\"", "\"formVersionId\":\"" + Item + "\",\"labelLanguage\"", StringComparison.Ordinal) },
        { "schema 2 listing a version twice", V2Vector.Replace("}]}", "},{\"formDefinitionId\":\"" + Form + "\",\"formVersionId\":\"" + Version + "\",\"labelLanguage\":\"fr\"}]}", StringComparison.Ordinal) },
        { "schema 3", V2Vector.Replace("\"schemaVersion\":2", "\"schemaVersion\":3", StringComparison.Ordinal) },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void AnyMixtureOrUnknownVersionIsRefused(string name, string json)
    {
        Assert.NotEqual(V1Vector, json);
        Assert.NotEqual(V2Vector, json);
        var ex = Assert.Throws<IntegrityFormatException>(() => ExportManifestJsonV1.Parse(Bytes(json)));
        Assert.False(string.IsNullOrEmpty(name + ex.Message));
    }

    [Fact]
    public void BothSchemaVersionsAreSupportedAndNoOther()
    {
        Assert.True(ExportManifestJsonV1.IsSupportedSchemaVersion(1));
        Assert.True(ExportManifestJsonV1.IsSupportedSchemaVersion(2));
        // Phase C17: schema 3 (governance intents) is supported too; nothing else is.
        Assert.True(ExportManifestJsonV1.IsSupportedSchemaVersion(3));
        Assert.False(ExportManifestJsonV1.IsSupportedSchemaVersion(0));
        Assert.False(ExportManifestJsonV1.IsSupportedSchemaVersion(4));
    }

    /// <summary>
    /// Phase C17 (format §4): schema 3 = schema 2 plus the governance members. Review C17-m5/m6: each definition version carries its layout
    /// digest and each history revision its accepted leaf count and value items (all required in schema 3).
    /// </summary>
    private static readonly string V3Vector = V2Vector
        .Replace("\"schemaVersion\":2", "\"schemaVersion\":3", StringComparison.Ordinal)
        .Replace("\"intent\":\"AuthorizedProjection\"", "\"intent\":\"MigrationPackage\"", StringComparison.Ordinal)
        .Replace("}]}", "}],\"governance\":{\"dataGovernanceGrantId\":\"" + Auth + "\",\"grantScopeKind\":\"Organization\",\"scopeFormDefinitionId\":null,\"approvedByUserId\":\"" + User + "\"," +
            "\"targetOrganizationId\":null,\"targetApprovedByUserId\":null,\"recordHistoryIncluded\":true,\"excludedChallengedRecordCount\":0}," +
            "\"definitions\":[{\"formDefinitionId\":\"" + Form + "\",\"entryName\":\"definitions/forms/" + Form + ".json\",\"versions\":[{\"formVersionId\":\"" + Version + "\",\"versionNumber\":1,\"entryName\":\"definitions/versions/" + Version + ".json\",\"layoutDigest\":\"" + Digest + "\"}]}]," +
            "\"histories\":[{\"formRecordId\":\"" + Record + "\",\"revisions\":[{\"contentRevision\":2,\"committedOperationId\":\"" + Operation + "\",\"entryName\":\"history/" + Record + "/2.json\",\"leafCount\":2," +
            "\"items\":[{\"itemKind\":\"FieldValue\",\"itemId\":\"" + Item + "\",\"fieldDefinitionId\":\"" + Field + "\",\"formRecordGroupId\":null}]}]}]," +
            "\"identitiesEntryName\":\"identities/principals.json\"}", StringComparison.Ordinal);

    [Fact]
    public void ASchema3ManifestRoundTripsWithItsGovernanceDefinitionsAndHistory()
    {
        var parsed = ExportManifestJsonV1.Parse(Bytes(V3Vector));
        Assert.Equal(ExportManifestJsonV1.SchemaVersion3, parsed.SchemaVersion);
        Assert.True(parsed.Governance!.RecordHistoryIncluded);
        Assert.Equal(1, parsed.Definitions!.Single().Versions.Single().VersionNumber);
        Assert.Equal(2, parsed.Histories!.Single().Revisions.Single().ContentRevision);
        Assert.Equal(V3Vector, Encoding.UTF8.GetString(ExportManifestJsonV1.Serialize(parsed)));
    }

    [Fact]
    public void GovernanceMembersBelongToSchema3AndSchema3NeedsAllOfThem()
    {
        // A schema 2 manifest carrying a governance member, and a schema 3 manifest without one, are both refused.
        Assert.Throws<IntegrityFormatException>(() => ExportManifestJsonV1.Parse(Bytes(V3Vector.Replace("\"schemaVersion\":3", "\"schemaVersion\":2", StringComparison.Ordinal))));
        Assert.Throws<IntegrityFormatException>(() => ExportManifestJsonV1.Parse(Bytes(V3Vector.Replace(",\"identitiesEntryName\":\"identities/principals.json\"", string.Empty, StringComparison.Ordinal))));
        Assert.Throws<IntegrityFormatException>(() => ExportManifestJsonV1.Parse(Bytes(V2Vector.Replace("\"schemaVersion\":2", "\"schemaVersion\":3", StringComparison.Ordinal))));
    }
}
