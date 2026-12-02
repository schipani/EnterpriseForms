#pragma warning disable CA1720 // Identifiers mirror the FieldDataType vocabulary of CLAUDE.md §2.2 (String, Integer, Decimal...).
using System.Globalization;
using System.Text.RegularExpressions;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;

namespace EnterpriseForms.Application.Features.FormRecords.Values;

public static class FieldDataTypes
{
    public const string String = "String";
    public const string Integer = "Integer";
    public const string Decimal = "Decimal";
    public const string Date = "Date";
    public const string DateTime = "DateTime";
    public const string Guid = "Guid";
    public const string Boolean = "Boolean";
    public const string Option = "Option";
    public const string File = "File";

    public static readonly IReadOnlySet<string> StageB = new HashSet<string>(StringComparer.Ordinal) { String, Integer, Decimal, Date, DateTime, Guid, Boolean, Option, File };
}

/// <summary>
/// Wire representation ↔ typed row. The API carries every value as an invariant string (ISO date, invariant decimal,
/// "true"/"false", option key); the codec validates the layout rules and produces the typed signed row. Invalid
/// values fail the whole write atomically (acceptance test 10).
/// </summary>
public static class FieldValueCodec
{
    /// <param name="availability">Phase C14b: the organization's effective option availability (§3.2); null = designer deactivation only
    /// (<see cref="OptionAvailability.DesignerOnly"/>, unit fixtures). Every user write path passes the organization's availability.</param>
    public static FieldValueRowBase CreateRow(FieldDefinition field, LayoutElement? element, IReadOnlyList<FieldOption> options, string wireValue, Guid tenantId, Guid formRecordId, Guid fieldValueItemId, DateTimeOffset now, Guid actorUserId, OptionAvailability? availability = null) =>
        CreateRowCore(field, element, options, wireValue, tenantId, formRecordId, fieldValueItemId, now, actorUserId, availability ?? OptionAvailability.DesignerOnly);

    /// <summary>
    /// OPT-4G1 (C-222): re-encodes a value that is already stored (carry-forward of an unchanged value, a protection migration,
    /// a protection reconciliation check). Identical to <see cref="CreateRow"/> except that a dropdown option is only required to
    /// exist for the field: a deactivated option is kept as stored, never cleared or remapped (CLAUDE.md §2.2, §4G). Whether a
    /// held unavailable option blocks a save is decided by the caller against the effective editable submission scope; a new
    /// selection always goes through <see cref="CreateRow"/>.
    /// </summary>
    public static FieldValueRowBase CreateStoredRow(FieldDefinition field, LayoutElement? element, IReadOnlyList<FieldOption> options, string wireValue, Guid tenantId, Guid formRecordId, Guid fieldValueItemId, DateTimeOffset now, Guid actorUserId) =>
        CreateRowCore(field, element, options, wireValue, tenantId, formRecordId, fieldValueItemId, now, actorUserId, requireAvailable: null);

    /// <param name="requireAvailable">The availability a new selection must satisfy; null for a stored value that is re-encoded as is.</param>
    private static FieldValueRowBase CreateRowCore(FieldDefinition field, LayoutElement? element, IReadOnlyList<FieldOption> options, string wireValue, Guid tenantId, Guid formRecordId, Guid fieldValueItemId, DateTimeOffset now, Guid actorUserId, OptionAvailability? requireAvailable)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(wireValue);
        var validation = element?.Validation ?? new LayoutValidation(false, null, null, null, null, null, null, null);
        FieldValueRowBase row = field.FieldDataType switch
        {
            FieldDataTypes.String => new FieldStringValue { FieldStringValueId = Guid.CreateVersion7(), StringValue = ValidateString(field, validation, wireValue) },
            FieldDataTypes.Integer => new FieldIntegerValue { FieldIntegerValueId = Guid.CreateVersion7(), IntegerValue = ValidateInteger(field, validation, wireValue) },
            FieldDataTypes.Decimal => new FieldDecimalValue { FieldDecimalValueId = Guid.CreateVersion7(), DecimalValue = ValidateDecimal(field, validation, wireValue) },
            FieldDataTypes.Date => new FieldDateValue { FieldDateValueId = Guid.CreateVersion7(), DateValue = ValidateDate(field, validation, wireValue) },
            FieldDataTypes.DateTime => new FieldDateTimeValue { FieldDateTimeValueId = Guid.CreateVersion7(), DateTimeValue = ValidateDateTime(field, validation, wireValue) },
            FieldDataTypes.Guid => new FieldGuidValue { FieldGuidValueId = Guid.CreateVersion7(), GuidValue = ValidateGuid(field, wireValue) },
            FieldDataTypes.Boolean => new FieldBooleanValue { FieldBooleanValueId = Guid.CreateVersion7(), BooleanValue = ValidateBoolean(field, wireValue) },
            FieldDataTypes.Option => new FieldOptionValue { FieldOptionValueId = Guid.CreateVersion7(), FieldOptionId = ValidateOption(field, options, wireValue, requireAvailable) },
            _ => throw new BusinessException("INVALID_REQUEST", 422, $"field '{field.FieldKey}' of type {field.FieldDataType} does not accept values") { Reason = ErrorReason.Of("FIELD_ACCEPTS_NO_VALUES").Key("fieldKey", field.FieldKey).Code("dataType", field.FieldDataType) },
        };
        row.TenantId = tenantId;
        row.FormRecordId = formRecordId;
        row.FieldDefinitionId = field.FieldDefinitionId;
        row.FormRecordGroupId = null;
        row.FieldValueItemId = fieldValueItemId;
        row.CreatedOn = now;
        row.CreatedByUserId = actorUserId;
        return row;
    }

    /// <summary>A multi-select dropdown stores one row per selected option (wire value: option keys joined by comma).</summary>
    public static bool IsMultiSelect(FieldDefinition field) =>
        field.FieldDataType == FieldDataTypes.Option && field.OptionSelectionMode == OptionSelectionModes.Multiple;

    /// <summary>One typed row per selected option of a multi-select field; every key must name an active option of the field and appear once.</summary>
    public static List<FieldValueRowBase> CreateSelectionRows(FieldDefinition field, LayoutElement? element, IReadOnlyList<FieldOption> options, IReadOnlyList<string> keys, Guid tenantId, Guid formRecordId, DateTimeOffset now, Guid actorUserId, Func<string, Guid>? existingItemIds = null, OptionAvailability? availability = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(keys);
        var rows = new List<FieldValueRowBase>();
        foreach (var key in keys)
        {
            var itemId = existingItemIds?.Invoke(key) ?? Guid.CreateVersion7();
            rows.Add(CreateRow(field, element, options, key, tenantId, formRecordId, itemId, now, actorUserId, availability));
        }

        return rows;
    }

    /// <summary>Wire value of a field from its stored rows: the single value, or for a multi-select the option keys in the options' display order joined by comma.</summary>
    public static string FormatField(FieldDefinition field, IEnumerable<FieldValueRowBase> rows, IReadOnlyDictionary<Guid, FieldOption> optionsById, DecryptedFieldValues decrypted)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(rows);
        var wires = rows.Select(r => Format(r, optionsById, decrypted)).ToList();
        if (!IsMultiSelect(field))
        {
            return wires.FirstOrDefault() ?? string.Empty;
        }

        var order = optionsById.Values.Where(o => o.FieldDefinitionId == field.FieldDefinitionId).ToDictionary(o => o.OptionKey, o => (o.OptionSortOrder, o.OptionKey), StringComparer.Ordinal);
        return string.Join(',', wires.Distinct(StringComparer.Ordinal).OrderBy(k => order.TryGetValue(k, out var o) ? o.OptionSortOrder : int.MaxValue).ThenBy(k => k, StringComparer.Ordinal));
    }

    /// <summary>
    /// Applies the field's storage protection to a validated typed row: an ApplicationEncrypted field stores the
    /// canonical wire string as an AES-GCM envelope (no typed plaintext row is ever persisted for it); a Standard field
    /// keeps the typed row. Called on every write path after validation, so protection cannot be skipped by a client.
    /// </summary>
    public static async Task<FieldValueRowBase> ProtectAsync(FieldValueRowBase typedRow, FieldDefinition field, IReadOnlyDictionary<Guid, FieldOption> optionsById, Encryption.IFieldEncryptionService encryption, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(typedRow);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(encryption);
        if (field.FieldProtectionMode != FieldProtectionModes.ApplicationEncrypted || typedRow is FieldEncryptedValue)
        {
            return typedRow;
        }

        var sealedRow = await encryption.EncryptAsync(new Encryption.FieldEncryptionContext(typedRow.TenantId, typedRow.FormRecordId, typedRow.FieldDefinitionId, typedRow.FieldValueItemId, field.FieldDataType), Format(typedRow, optionsById), Documents.Ports.EncryptionKeyPurpose.FieldValue, cancellationToken).ConfigureAwait(false);
        sealedRow.FormRecordGroupId = typedRow.FormRecordGroupId;
        sealedRow.CreatedOn = typedRow.CreatedOn;
        sealedRow.CreatedByUserId = typedRow.CreatedByUserId;

        // E3-M2c OD-M2c-02a: only an envelope freshly sealed here, from this operation's own input, may later be decrypted in
        // self-sealed mode (an already-encrypted row passed in is returned above unchanged and is never registered).
        SelfSealedFieldValues.Register(sealedRow);
        return sealedRow;
    }

    /// <summary>
    /// E3-M2c OD-M2c-02a Mode A: invariant wire string of a stored row of an Authority-verified read; an encrypted row is decrypted
    /// (authenticated) through the verified reader (strict S-8 dispatch, FieldValue key of the row's tenant).
    /// </summary>
    public static async Task<string> FormatAsync(ISignedContentRow row, IReadOnlyDictionary<Guid, FieldOption> optionsById, Encryption.IFieldEncryptionService encryption, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encryption);
        if (row is FieldEncryptedValue encrypted)
        {
            var plaintexts = await encryption.DecryptVerifiedAsync(encrypted.TenantId, [encrypted], cancellationToken).ConfigureAwait(false);
            return plaintexts.Count == 1 ? plaintexts[0] : throw new InvalidOperationException("the verified reader returned a different number of values");
        }

        return Format(row, optionsById);
    }

    /// <summary>
    /// E3-M2c OD-M2c-02a Mode B: invariant wire string of a row this operation itself just sealed (<see cref="ProtectAsync"/>), for
    /// a self-check of its own output. Any other encrypted row is refused before any key operation; stored content uses
    /// <see cref="FormatAsync"/>.
    /// </summary>
    public static async Task<string> FormatSelfSealedAsync(ISignedContentRow row, IReadOnlyDictionary<Guid, FieldOption> optionsById, Encryption.IFieldEncryptionService encryption, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encryption);
        if (row is FieldEncryptedValue encrypted)
        {
            SelfSealedFieldValues.RequireAll([encrypted]);
            return await encryption.DecryptAsync(encrypted, Documents.Ports.EncryptionKeyPurpose.FieldValue, cancellationToken).ConfigureAwait(false);
        }

        return Format(row, optionsById);
    }

    /// <summary>
    /// Invariant wire string of a stored row for synchronous projection and validation code: an encrypted row's plaintext comes
    /// from <paramref name="decrypted"/>, the result of the operation's asynchronous decryption step (nothing is decrypted here;
    /// an encrypted row that was not decrypted for the operation is a programming error and fails closed).
    /// </summary>
    public static string Format(ISignedContentRow row, IReadOnlyDictionary<Guid, FieldOption> optionsById, DecryptedFieldValues decrypted)
    {
        ArgumentNullException.ThrowIfNull(decrypted);
        return row is FieldEncryptedValue encrypted ? decrypted.WireOf(encrypted) : Format(row, optionsById);
    }

    /// <summary>Invariant wire string of a stored plaintext row. Encrypted rows are never formatted here (no accidental plaintext path).</summary>
    public static string Format(ISignedContentRow row, IReadOnlyDictionary<Guid, FieldOption> optionsById)
    {
        ArgumentNullException.ThrowIfNull(optionsById);
        return row switch
        {
            FieldEncryptedValue => throw new InvalidOperationException("an encrypted value cannot be formatted without the field encryption service"),
            FieldStringValue v => v.StringValue,
            FieldIntegerValue v => v.IntegerValue.ToString(CultureInfo.InvariantCulture),
            FieldDecimalValue v => v.DecimalValue.ToString(CultureInfo.InvariantCulture),
            FieldDateValue v => v.DateValue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            FieldDateTimeValue v => v.DateTimeValue.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            FieldGuidValue v => v.GuidValue.ToString("D"),
            FieldBooleanValue v => v.BooleanValue ? "true" : "false",
            FieldOptionValue v => optionsById.TryGetValue(v.FieldOptionId, out var option) ? option.OptionKey : v.FieldOptionId.ToString("D"),
            _ => string.Empty,
        };
    }

    /// <summary>Required-field check after all values of a write are known (create and full-snapshot update).</summary>
    public static void RequireMandatoryFields(FormLayout layout, IReadOnlyDictionary<Guid, FieldDefinition> fieldsById, IReadOnlySet<Guid> presentFieldIds)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fieldsById);
        ArgumentNullException.ThrowIfNull(presentFieldIds);
        var missing = layout.Elements
            .Where(e => e.Kind == LayoutElementKinds.Field && e.Validation.Required && e.FieldDefinitionId is { } id && fieldsById.ContainsKey(id) && !presentFieldIds.Contains(id))
            .Select(e => fieldsById[e.FieldDefinitionId!.Value].FieldKey)
            .ToList();
        if (missing.Count > 0)
        {
            throw new BusinessException("VALIDATION_FAILED", 422, "required fields missing: " + string.Join(", ", missing)) { Reason = ErrorReason.Of("REQUIRED_VALUE_MISSING"), FieldKeys = missing };
        }
    }

    private static string ValidateString(FieldDefinition field, LayoutValidation v, string value)
    {
        var max = v.MaxLength ?? 4000;
        if (value.Length > max || value.Length < (v.MinLength ?? 0))
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' length must be {v.MinLength ?? 0}..{max}") { Reason = ErrorReason.Of("LENGTH_OUT_OF_RANGE").Key("fieldKey", field.FieldKey).Number("minLength", v.MinLength ?? 0).Number("maxLength", max), FieldKeys = [field.FieldKey] };
        }

        if (v.Pattern is not null && !Regex.IsMatch(value, "^(?:" + v.Pattern + ")$", RegexOptions.None, TimeSpan.FromMilliseconds(100)))
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' does not match the required pattern") { Reason = ErrorReason.Of("PATTERN_MISMATCH").Key("fieldKey", field.FieldKey), FieldKeys = [field.FieldKey] };
        }

        return value;
    }

    private static long ValidateInteger(FieldDefinition field, LayoutValidation v, string value)
    {
        if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' must be an integer") { Reason = ErrorReason.Of("INTEGER_REQUIRED").Key("fieldKey", field.FieldKey), FieldKeys = [field.FieldKey] };
        }

        if (parsed < (v.Minimum ?? long.MinValue) || parsed > (v.Maximum ?? long.MaxValue))
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' is outside {v.Minimum}..{v.Maximum}") { Reason = ErrorReason.Of("NUMBER_OUT_OF_RANGE").Key("fieldKey", field.FieldKey).DecimalNumber("minimum", v.Minimum).DecimalNumber("maximum", v.Maximum), FieldKeys = [field.FieldKey] };
        }

        return parsed;
    }

    private static decimal ValidateDecimal(FieldDefinition field, LayoutValidation v, string value)
    {
        if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) || decimal.Round(parsed, 4) != parsed || Math.Abs(parsed) >= 1_000_000_000_000_000m)
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' must be a decimal with at most 4 fraction digits") { Reason = ErrorReason.Of("DECIMAL_FORMAT_INVALID").Key("fieldKey", field.FieldKey).Number("maxFractionDigits", 4), FieldKeys = [field.FieldKey] };
        }

        if (parsed < (v.Minimum ?? decimal.MinValue) || parsed > (v.Maximum ?? decimal.MaxValue))
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' is outside {v.Minimum}..{v.Maximum}") { Reason = ErrorReason.Of("NUMBER_OUT_OF_RANGE").Key("fieldKey", field.FieldKey).DecimalNumber("minimum", v.Minimum).DecimalNumber("maximum", v.Maximum), FieldKeys = [field.FieldKey] };
        }

        return parsed;
    }

    private static DateOnly ValidateDate(FieldDefinition field, LayoutValidation v, string value)
    {
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' must be an ISO date (yyyy-MM-dd)") { Reason = ErrorReason.Of("DATE_FORMAT_INVALID").Key("fieldKey", field.FieldKey), FieldKeys = [field.FieldKey] };
        }

        if (parsed < (v.MinDate ?? DateOnly.MinValue) || parsed > (v.MaxDate ?? DateOnly.MaxValue))
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' is outside the permitted date range") { Reason = ErrorReason.Of("DATE_OUT_OF_RANGE").Key("fieldKey", field.FieldKey), FieldKeys = [field.FieldKey] };
        }

        return parsed;
    }

    /// <summary>ISO 8601 instant with an explicit offset or Z; stored and signed as UTC at second precision (the canonical timestamp encoding is second-exact, so sub-second input is rejected rather than silently truncated).</summary>
    private static DateTimeOffset ValidateDateTime(FieldDefinition field, LayoutValidation v, string value)
    {
        if (!DateTimeOffset.TryParseExact(value, ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mmK"], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' must be an ISO 8601 instant with offset (yyyy-MM-ddTHH:mm:ssZ)") { Reason = ErrorReason.Of("DATE_TIME_FORMAT_INVALID").Key("fieldKey", field.FieldKey), FieldKeys = [field.FieldKey] };
        }

        var date = DateOnly.FromDateTime(parsed.UtcDateTime);
        if (date < (v.MinDate ?? DateOnly.MinValue) || date > (v.MaxDate ?? DateOnly.MaxValue))
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' is outside the permitted date range") { Reason = ErrorReason.Of("DATE_OUT_OF_RANGE").Key("fieldKey", field.FieldKey), FieldKeys = [field.FieldKey] };
        }

        return new DateTimeOffset(parsed.UtcDateTime, TimeSpan.Zero);
    }

    private static Guid ValidateGuid(FieldDefinition field, string value)
    {
        if (!Guid.TryParseExact(value, "D", out var parsed) || parsed == Guid.Empty)
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' must be a non-empty UUID in canonical form") { Reason = ErrorReason.Of("UUID_FORMAT_INVALID").Key("fieldKey", field.FieldKey), FieldKeys = [field.FieldKey] };
        }

        return parsed;
    }

    private static bool ValidateBoolean(FieldDefinition field, string value) => value switch
    {
        "true" => true,
        "false" => false,
        _ => throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' must be true or false") { Reason = ErrorReason.Of("BOOLEAN_REQUIRED").Key("fieldKey", field.FieldKey) },
    };

    /// <summary>
    /// The one availability validator (OPT-4G1, C-222; Phase C14b WP-0 §3.2): the key must name an option of the field; a new selection
    /// must also be effectively available — designer-active AND not disabled by the organization (a <c>FIELD_OPTION</c> overlay, or the
    /// <c>LIST_OPTION</c> policy of the list item it was copied from). The refusal names only the caller's own field, with the cause.
    /// Parent compatibility of a dependent field is checked by the record write with the whole scope (it needs the parent's value).
    /// </summary>
    private static Guid ValidateOption(FieldDefinition field, IReadOnlyList<FieldOption> options, string value, OptionAvailability? requireAvailable)
    {
        var option = options.FirstOrDefault(o => o.FieldDefinitionId == field.FieldDefinitionId && o.OptionKey == value);
        if (option is null)
        {
            throw new BusinessException("VALIDATION_FAILED", 422, $"field '{field.FieldKey}' has no option '{value}'") { Reason = ErrorReason.Of("OPTION_UNKNOWN").Key("fieldKey", field.FieldKey), FieldKeys = [field.FieldKey] };
        }

        if (requireAvailable is not null && requireAvailable.StatusOf(option) is var status && status != Domain.Features.Organizations.CatalogAvailabilityStatus.Available)
        {
            // OPT-4G1 shape unchanged (code and field key of the caller's own submission); Phase C14b adds the cause as the reason.
            throw new BusinessException(OptionUnavailableException.Code, 422, $"option '{value}' of field '{field.FieldKey}' is no longer available") { FieldKeys = [field.FieldKey], Reason = OptionUnavailableException.ReasonFor(OptionUnavailableCauseCodes.Of(status)) };
        }

        return option.FieldOptionId;
    }
}
