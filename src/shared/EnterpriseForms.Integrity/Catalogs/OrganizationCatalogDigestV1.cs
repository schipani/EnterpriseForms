using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace EnterpriseForms.Integrity.Catalogs;

/// <summary>
/// Phase C14b (design §3.7, G21 §4.10; delta-review disposition M5): the closed set of twelve organization catalogue head keys, one
/// Authority head per <c>(organization, head key)</c>. The nine policy types cover the organization's availability policy rows of that
/// type; <c>ORGANIZATION_DEFAULTS</c> the organization settings defaults and the organization list configurations (default item,
/// enablement); <c>LIST_DEPENDENCY</c> the organization-scoped list option dependencies; <c>OPTION_AFFINITY</c> the organization's
/// affinity overrides (ordering only, never fenced). Designer-edited list content is not headed (G21 form metadata). Identifiers keep
/// CLAUDE.md's spelling (C-229).
/// </summary>
public static class OrganizationCatalogTypeKeys
{
    public const string Region = "REGION";
    public const string Country = "COUNTRY";
    public const string AdministrativeDivision = "ADMINISTRATIVE_DIVISION";
    public const string TimeZone = "TIME_ZONE";
    public const string Language = "LANGUAGE";
    public const string DateFormat = "DATE_FORMAT";
    public const string NumberFormat = "NUMBER_FORMAT";
    public const string ListOption = "LIST_OPTION";
    public const string FieldOption = "FIELD_OPTION";
    public const string OrganizationDefaults = "ORGANIZATION_DEFAULTS";
    public const string ListDependency = "LIST_DEPENDENCY";
    public const string OptionAffinity = "OPTION_AFFINITY";

    /// <summary>The nine availability-policy types (each has an <c>option_policies</c> section).</summary>
    public static readonly IReadOnlyList<string> PolicyTypes = [Region, Country, AdministrativeDivision, TimeZone, Language, DateFormat, NumberFormat, ListOption, FieldOption];

    /// <summary>The seven global reference types (their policy rows carry the entry's natural key).</summary>
    public static readonly IReadOnlyList<string> ReferenceTypes = [Region, Country, AdministrativeDivision, TimeZone, Language, DateFormat, NumberFormat];

    /// <summary>All twelve head keys, in the documented order.</summary>
    public static readonly IReadOnlyList<string> All = [.. PolicyTypes, OrganizationDefaults, ListDependency, OptionAffinity];

    /// <summary>The policy types an affinity override may reference (reference types and list items).</summary>
    public static readonly IReadOnlyList<string> AffinityTargetTypes = [.. ReferenceTypes, ListOption];

    public static bool IsKnown(string? key) => key is not null && All.Contains(key, StringComparer.Ordinal);
}

/// <summary>Section names of <c>organization-catalog/v1</c> (fixed order per type, see <see cref="OrganizationCatalogDigestV1.SectionsOf"/>).</summary>
public static class OrganizationCatalogSectionNames
{
    public const string OptionPolicies = "option_policies";
    public const string OptionAffinities = "option_affinities";
    public const string ListConfigurations = "list_configurations";
    public const string ListDependencies = "list_dependencies";
    public const string OrganizationDefaults = "organization_defaults";
}

/// <summary>
/// One organization availability policy row (<c>organization_catalog_option_policies</c>): the typed catalogue entry id of the row's
/// type and its enabled flag. <c>CatalogOptionKey</c> is the entry's stable natural key from the verified reference snapshot (region
/// code, ISO 3166-1/3166-2 code, IANA id, BCP 47 tag or preset key) and is required exactly for the seven reference types, so the
/// Authority can check defaults and the <c>en</c> fallback against the body. <c>FormDefinitionId</c> is required exactly for
/// <c>FIELD_OPTION</c> rows (the form the field option belongs to, so the Authority can check OD-C14b-9 (a) on every changed row).
/// No reason text, revision or audit column is covered (they describe history, not meaning).
/// </summary>
public sealed record CatalogOptionPolicyRowV1(Guid CatalogOptionId, bool IsOptionEnabled, string? CatalogOptionKey = null, Guid? FormDefinitionId = null);

/// <summary>
/// An organization-scoped <c>option_geographic_affinities</c> override row (OPTION_AFFINITY head): the typed entry it reorders (its
/// policy type and id; exactly one of country and region).
/// </summary>
public sealed record CatalogOptionAffinityRowV1(Guid OptionGeographicAffinityId, string CatalogTypeKey, Guid CatalogOptionId, Guid? CountryId, Guid? GeographicRegionId, int AffinityPriority);

/// <summary>An <c>organization_list_configurations</c> row (ORGANIZATION_DEFAULTS head).</summary>
public sealed record CatalogListConfigurationRowV1(Guid OrganizationListConfigurationId, Guid OptionListId, bool IsListEnabled, Guid? DefaultOptionListItemId);

/// <summary>An organization-scoped <c>list_option_dependencies</c> row (<c>tenant_id</c> = the organization; LIST_DEPENDENCY head).</summary>
public sealed record CatalogListDependencyRowV1(Guid ListOptionDependencyId, Guid ParentOptionListItemId, Guid ChildOptionListItemId, int DependencySortOrder);

/// <summary>
/// The <c>organization_settings</c> defaults (ORGANIZATION_DEFAULTS head), as stored: natural-key columns for country, zone, language
/// and presets; the nullable region id (design §3.1).
/// </summary>
public sealed record CatalogOrganizationDefaultsRowV1(string DefaultCountryCode, Guid? DefaultRegionId, string DefaultIanaTimeZoneId, string DefaultLanguageCode, string DefaultDateFormatPresetKey, string DefaultNumberFormatPresetKey);

/// <summary>
/// The complete canonical policy body of one head (never a delta): every covered row of the organization for that head. Sections that
/// do not belong to the type must be empty (null is read as empty). <c>OrganizationDefaults</c> null = the organization has no settings row.
/// </summary>
public sealed record OrganizationCatalogBodyV1(
    string CatalogTypeKey,
    IReadOnlyList<CatalogOptionPolicyRowV1>? OptionPolicies = null,
    IReadOnlyList<CatalogOptionAffinityRowV1>? OptionAffinities = null,
    IReadOnlyList<CatalogListConfigurationRowV1>? ListConfigurations = null,
    IReadOnlyList<CatalogListDependencyRowV1>? ListDependencies = null,
    CatalogOrganizationDefaultsRowV1? OrganizationDefaults = null);

/// <summary>
/// Phase C14b: canonical digest <c>organization-catalog/v1</c> of one organization catalogue head (design §3.7; G21 §4.3.2/§4.10
/// encoding rules; normative description in <c>docs/dynamic-forms/organization-catalog-format.md</c>; vectors in
/// <c>trust_authority/organization-catalog-v1.test-vectors.json</c>). Computed identically by the Authority (which holds the head) and
/// by the business (which recomputes it over its stored rows on every lookup and every validating save). Ids, flags, sort orders and
/// codes only — never display text. Unkeyed: the anchor is the Authority-held value. Every malformed body is refused
/// (<see cref="IntegrityFormatException"/>), never normalized.
/// <code>
/// digest = SHA-256(
///      UInt16BE(len) || ASCII("EnterpriseForms/OrganizationCatalog/v1")
///   || UUID16(organization_id)
///   || UInt16BE(len) || ASCII(catalog_type_key)
///   || UInt32BE(section_count)
///   || for each section of the type, in fixed order:
///        UInt16BE(len) || ASCII(section_name) || UInt32BE(row_count)
///        || for each row, ascending by its UUID16 sort key (unsigned bytes):
///             UInt32BE(column_count) || for each column, ascending by name:
///                  UInt16BE(len) || ASCII(column_name) || tag || value )
/// </code>
/// Tags as row-integrity v1: 0x00 NULL, 0x01 Boolean, 0x02 Int32, 0x07 Uuid, 0x08 Text (UInt32BE length, UTF-8; ASCII-printable
/// identifiers only).
/// </summary>
public static class OrganizationCatalogDigestV1
{
    public const string SchemeName = "organization-catalog/v1";
    public const string Domain = "EnterpriseForms/OrganizationCatalog/v1";

    /// <summary>Upper bound of rows per section accepted by the encoder (bounded Authority journal bodies).</summary>
    public const int MaximumRowsPerSection = 10_000;

    private const byte TagNull = 0x00;
    private const byte TagBoolean = 0x01;
    private const byte TagInt32 = 0x02;
    private const byte TagUuid = 0x07;
    private const byte TagText = 0x08;

    /// <summary>The sections of a type, in their fixed order.</summary>
    public static IReadOnlyList<string> SectionsOf(string catalogTypeKey) => catalogTypeKey switch
    {
        OrganizationCatalogTypeKeys.OrganizationDefaults => [OrganizationCatalogSectionNames.OrganizationDefaults, OrganizationCatalogSectionNames.ListConfigurations],
        OrganizationCatalogTypeKeys.ListDependency => [OrganizationCatalogSectionNames.ListDependencies],
        OrganizationCatalogTypeKeys.OptionAffinity => [OrganizationCatalogSectionNames.OptionAffinities],
        _ when OrganizationCatalogTypeKeys.PolicyTypes.Contains(catalogTypeKey, StringComparer.Ordinal) => [OrganizationCatalogSectionNames.OptionPolicies],
        _ => throw Invalid("unknown catalog_type_key"),
    };

    /// <summary>The digest of the empty body of a head key (no covered rows).</summary>
    public static byte[] EmptyDigest(Guid organizationId, string catalogTypeKey) => Digest(organizationId, new OrganizationCatalogBodyV1(catalogTypeKey));

    public static byte[] Digest(Guid organizationId, OrganizationCatalogBodyV1 body) => SHA256.HashData(Encode(organizationId, body));

    public static string DigestHex(Guid organizationId, OrganizationCatalogBodyV1 body) => Convert.ToHexStringLower(Digest(organizationId, body));

    /// <summary>The canonical bytes (validated). Exposed for vectors and diagnostics.</summary>
    public static byte[] Encode(Guid organizationId, OrganizationCatalogBodyV1 body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (organizationId == Guid.Empty)
        {
            throw Invalid("organization_id is empty");
        }

        var sections = SectionsOf(body.CatalogTypeKey);
        Validate(body, sections);

        var writer = new Writer();
        writer.Ascii16(Domain);
        writer.Uuid(organizationId);
        writer.Ascii16(body.CatalogTypeKey);
        writer.UInt32((uint)sections.Count);
        foreach (var section in sections)
        {
            writer.Ascii16(section);
            var rows = RowsOf(body, section);
            writer.UInt32((uint)rows.Count);
            foreach (var row in rows)
            {
                writer.UInt32((uint)row.Count);
                foreach (var (name, write) in row)
                {
                    writer.Ascii16(name);
                    write(writer);
                }
            }
        }

        return writer.ToArray();
    }

    private static void Validate(OrganizationCatalogBodyV1 body, IReadOnlyList<string> sections)
    {
        bool Has(string section) => sections.Contains(section, StringComparer.Ordinal);
        var policies = body.OptionPolicies ?? [];
        var affinities = body.OptionAffinities ?? [];
        var configurations = body.ListConfigurations ?? [];
        var dependencies = body.ListDependencies ?? [];

        if ((!Has(OrganizationCatalogSectionNames.OptionPolicies) && policies.Count > 0)
            || (!Has(OrganizationCatalogSectionNames.OptionAffinities) && affinities.Count > 0)
            || (!Has(OrganizationCatalogSectionNames.ListConfigurations) && configurations.Count > 0)
            || (!Has(OrganizationCatalogSectionNames.ListDependencies) && dependencies.Count > 0)
            || (!Has(OrganizationCatalogSectionNames.OrganizationDefaults) && body.OrganizationDefaults is not null))
        {
            throw Invalid("a section that does not belong to the catalog type is not empty");
        }

        if (policies.Count > MaximumRowsPerSection || affinities.Count > MaximumRowsPerSection || configurations.Count > MaximumRowsPerSection || dependencies.Count > MaximumRowsPerSection)
        {
            throw Invalid($"a section has more than {MaximumRowsPerSection} rows");
        }

        var fieldOption = body.CatalogTypeKey == OrganizationCatalogTypeKeys.FieldOption;
        var reference = OrganizationCatalogTypeKeys.ReferenceTypes.Contains(body.CatalogTypeKey, StringComparer.Ordinal);
        foreach (var policy in policies)
        {
            if (policy is null || policy.CatalogOptionId == Guid.Empty || (fieldOption ? policy.FormDefinitionId is null || policy.FormDefinitionId == Guid.Empty : policy.FormDefinitionId is not null)
                || (!reference && policy.CatalogOptionKey is not null))
            {
                throw Invalid("an option policy row is malformed (form_definition_id exactly for FIELD_OPTION, catalog_option_key exactly for reference types)");
            }

            if (reference)
            {
                RequireIdentifier(policy.CatalogOptionKey, "catalog_option_key");
            }
        }

        RequireUnique(policies.Select(p => p.CatalogOptionId), "option policy catalog_option_id");
        if (reference)
        {
            RequireUnique(policies.Select(p => p.CatalogOptionKey!), "option policy catalog_option_key");
        }

        foreach (var affinity in affinities)
        {
            if (affinity is null || affinity.OptionGeographicAffinityId == Guid.Empty || affinity.CatalogOptionId == Guid.Empty
                || !OrganizationCatalogTypeKeys.AffinityTargetTypes.Contains(affinity.CatalogTypeKey, StringComparer.Ordinal)
                || (affinity.CountryId is null) == (affinity.GeographicRegionId is null) || affinity.CountryId == Guid.Empty || affinity.GeographicRegionId == Guid.Empty)
            {
                throw Invalid("an affinity row is malformed (a reference or list type, exactly one of country_id and geographic_region_id)");
            }
        }

        RequireUnique(affinities.Select(a => a.OptionGeographicAffinityId), "option_geographic_affinity_id");
        RequireUnique(affinities.Select(a => (a.CatalogTypeKey, a.CatalogOptionId, a.CountryId, a.GeographicRegionId)), "affinity entry/geography pair");

        foreach (var configuration in configurations)
        {
            if (configuration is null || configuration.OrganizationListConfigurationId == Guid.Empty || configuration.OptionListId == Guid.Empty || configuration.DefaultOptionListItemId == Guid.Empty)
            {
                throw Invalid("a list configuration row is malformed");
            }
        }

        RequireUnique(configurations.Select(c => c.OrganizationListConfigurationId), "organization_list_configuration_id");
        RequireUnique(configurations.Select(c => c.OptionListId), "list configuration option_list_id");

        foreach (var dependency in dependencies)
        {
            if (dependency is null || dependency.ListOptionDependencyId == Guid.Empty || dependency.ParentOptionListItemId == Guid.Empty || dependency.ChildOptionListItemId == Guid.Empty
                || dependency.ParentOptionListItemId == dependency.ChildOptionListItemId)
            {
                throw Invalid("a list dependency row is malformed (a self reference is refused)");
            }
        }

        RequireUnique(dependencies.Select(d => d.ListOptionDependencyId), "list_option_dependency_id");
        RequireUnique(dependencies.Select(d => (d.ParentOptionListItemId, d.ChildOptionListItemId)), "list dependency parent/child pair");

        if (body.OrganizationDefaults is { } defaults)
        {
            if (defaults.DefaultRegionId == Guid.Empty)
            {
                throw Invalid("default_region_id is empty");
            }

            RequireIdentifier(defaults.DefaultCountryCode, "default_country_code");
            RequireIdentifier(defaults.DefaultIanaTimeZoneId, "default_iana_time_zone_id");
            RequireIdentifier(defaults.DefaultLanguageCode, "default_language_code");
            RequireIdentifier(defaults.DefaultDateFormatPresetKey, "default_date_format_preset_key");
            RequireIdentifier(defaults.DefaultNumberFormatPresetKey, "default_number_format_preset_key");
        }
    }

    private static List<List<(string Name, Action<Writer> Write)>> RowsOf(OrganizationCatalogBodyV1 body, string section)
    {
        var fieldOption = body.CatalogTypeKey == OrganizationCatalogTypeKeys.FieldOption;
        var reference = OrganizationCatalogTypeKeys.ReferenceTypes.Contains(body.CatalogTypeKey, StringComparer.Ordinal);
        return section switch
        {
            OrganizationCatalogSectionNames.OptionPolicies => (body.OptionPolicies ?? []).OrderBy(p => p.CatalogOptionId, UuidOrder.Instance).Select(p =>
            {
                var row = new List<(string, Action<Writer>)> { ("catalog_option_id", w => w.UuidValue(p.CatalogOptionId)) };
                if (reference)
                {
                    row.Add(("catalog_option_key", w => w.TextValue(p.CatalogOptionKey!)));
                }

                if (fieldOption)
                {
                    row.Add(("form_definition_id", w => w.UuidValue(p.FormDefinitionId!.Value)));
                }

                row.Add(("is_option_enabled", w => w.BooleanValue(p.IsOptionEnabled)));
                return row;
            }).ToList(),
            OrganizationCatalogSectionNames.OptionAffinities => (body.OptionAffinities ?? []).OrderBy(a => a.OptionGeographicAffinityId, UuidOrder.Instance).Select(a => new List<(string, Action<Writer>)>
            {
                ("affinity_priority", w => w.Int32Value(a.AffinityPriority)),
                ("catalog_option_id", w => w.UuidValue(a.CatalogOptionId)),
                ("catalog_type_key", w => w.TextValue(a.CatalogTypeKey)),
                ("country_id", w => w.NullableUuidValue(a.CountryId)),
                ("geographic_region_id", w => w.NullableUuidValue(a.GeographicRegionId)),
                ("option_geographic_affinity_id", w => w.UuidValue(a.OptionGeographicAffinityId)),
            }).ToList(),
            OrganizationCatalogSectionNames.ListConfigurations => (body.ListConfigurations ?? []).OrderBy(c => c.OrganizationListConfigurationId, UuidOrder.Instance).Select(c => new List<(string, Action<Writer>)>
            {
                ("default_option_list_item_id", w => w.NullableUuidValue(c.DefaultOptionListItemId)),
                ("is_list_enabled", w => w.BooleanValue(c.IsListEnabled)),
                ("option_list_id", w => w.UuidValue(c.OptionListId)),
                ("organization_list_configuration_id", w => w.UuidValue(c.OrganizationListConfigurationId)),
            }).ToList(),
            OrganizationCatalogSectionNames.ListDependencies => (body.ListDependencies ?? []).OrderBy(d => d.ListOptionDependencyId, UuidOrder.Instance).Select(d => new List<(string, Action<Writer>)>
            {
                ("child_option_list_item_id", w => w.UuidValue(d.ChildOptionListItemId)),
                ("dependency_sort_order", w => w.Int32Value(d.DependencySortOrder)),
                ("list_option_dependency_id", w => w.UuidValue(d.ListOptionDependencyId)),
                ("parent_option_list_item_id", w => w.UuidValue(d.ParentOptionListItemId)),
            }).ToList(),
            OrganizationCatalogSectionNames.OrganizationDefaults => body.OrganizationDefaults is { } d
                ? [new List<(string, Action<Writer>)>
                {
                    ("default_country_code", w => w.TextValue(d.DefaultCountryCode)),
                    ("default_date_format_preset_key", w => w.TextValue(d.DefaultDateFormatPresetKey)),
                    ("default_iana_time_zone_id", w => w.TextValue(d.DefaultIanaTimeZoneId)),
                    ("default_language_code", w => w.TextValue(d.DefaultLanguageCode)),
                    ("default_number_format_preset_key", w => w.TextValue(d.DefaultNumberFormatPresetKey)),
                    ("default_region_id", w => w.NullableUuidValue(d.DefaultRegionId)),
                }]
                : [],
            _ => throw Invalid("unknown section"),
        };
    }

    private static void RequireUnique<T>(IEnumerable<T> keys, string what)
    {
        var seen = new HashSet<T>();
        foreach (var key in keys)
        {
            if (!seen.Add(key))
            {
                throw new IntegrityFormatException(IntegrityFormatErrorCode.DuplicateItemKey, $"organization catalog: duplicate {what}");
            }
        }
    }

    /// <summary>Stored natural-key identifiers (ISO codes, IANA ids, BCP 47 tags, preset keys): 1..64 printable ASCII characters without spaces.</summary>
    private static void RequireIdentifier(string? value, string column)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64 || value.Any(c => c is < '!' or > '~'))
        {
            throw new IntegrityFormatException(IntegrityFormatErrorCode.TextInvalidUnicode, $"organization catalog: {column} must be 1..64 printable ASCII characters");
        }
    }

    private static IntegrityFormatException Invalid(string detail) => new(IntegrityFormatErrorCode.TypeMismatch, "organization catalog: " + detail);

    /// <summary>Unsigned byte order of the RFC 4122 network-order bytes (= the canonical lower-case hex string order).</summary>
    private sealed class UuidOrder : IComparer<Guid>
    {
        public static readonly UuidOrder Instance = new();

        public int Compare(Guid x, Guid y)
        {
            Span<byte> a = stackalloc byte[16];
            Span<byte> b = stackalloc byte[16];
            x.TryWriteBytes(a, bigEndian: true, out _);
            y.TryWriteBytes(b, bigEndian: true, out _);
            return a.SequenceCompareTo(b);
        }
    }

    private sealed class Writer
    {
        private readonly ArrayBufferWriter<byte> buffer = new();

        public void Ascii16(string value)
        {
            var bytes = Encoding.ASCII.GetBytes(value);
            Span<byte> length = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(length, checked((ushort)bytes.Length));
            buffer.Write(length);
            buffer.Write(bytes);
        }

        public void UInt32(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            buffer.Write(bytes);
        }

        public void Uuid(Guid value)
        {
            Span<byte> bytes = stackalloc byte[16];
            value.TryWriteBytes(bytes, bigEndian: true, out _);
            buffer.Write(bytes);
        }

        public void UuidValue(Guid value)
        {
            Byte(TagUuid);
            Uuid(value);
        }

        public void NullableUuidValue(Guid? value)
        {
            if (value is { } id)
            {
                UuidValue(id);
            }
            else
            {
                Byte(TagNull);
            }
        }

        public void BooleanValue(bool value)
        {
            Byte(TagBoolean);
            Byte(value ? (byte)0x01 : (byte)0x00);
        }

        public void Int32Value(int value)
        {
            Byte(TagInt32);
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, value);
            buffer.Write(bytes);
        }

        public void TextValue(string value)
        {
            Byte(TagText);
            var bytes = Encoding.UTF8.GetBytes(value);
            UInt32((uint)bytes.Length);
            buffer.Write(bytes);
        }

        public byte[] ToArray() => buffer.WrittenSpan.ToArray();

        private void Byte(byte value) => buffer.Write([value]);
    }
}
