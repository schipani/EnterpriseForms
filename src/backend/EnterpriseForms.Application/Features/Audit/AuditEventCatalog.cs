using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using EnterpriseForms.Domain.Features.Audit;

namespace EnterpriseForms.Application.Features.Audit;

/// <summary>How an allowlisted metadata value is rendered and the shape it must have (anything else is withheld).</summary>
public enum AuditMetadataKind
{
    /// <summary>A uuid, a lower-case hex digest or an integer id.</summary>
    Identifier,

    /// <summary>An integer, or the number of items of an array (never the items).</summary>
    Count,

    /// <summary>A short status word or a boolean.</summary>
    Status,

    /// <summary>A structured code (classification, role, reason code, IANA zone, ISO time …), or a short list of codes.</summary>
    Code,

    /// <summary>A directory display name: form, team or user (D8-67a). Never a field label.</summary>
    DirectoryName,
}

/// <summary>Where an event's description comes from.</summary>
public enum AuditDescriptionPolicy
{
    /// <summary>The catalog's fixed sentence; the stored text is never shown.</summary>
    Catalog,

    /// <summary>The stored text, only when it matches the entry's exact pattern (composed from codes); otherwise the catalog sentence.</summary>
    StoredSafe,
}

public sealed record AuditMetadataRule(string Key, string Label, AuditMetadataKind Kind);

public sealed record AuditWithheldRule(string Key, string Label, string Policy);

public sealed record AuditCatalogEntry(string Action, string Label, string Description, AuditDescriptionPolicy DescriptionPolicy, IReadOnlyList<AuditMetadataRule> Shown, IReadOnlyList<AuditWithheldRule> Withheld, Regex? StoredDescriptionPattern = null);

/// <summary>
/// An allowlisted metadata value. C14: <c>BooleanValue</c> is the authoritative value of a boolean item (the client renders it); its
/// <c>Value</c> "Yes"/"No" is a deprecated English fallback. Other values are codes, counts, ids or directory names.
/// </summary>
public sealed record RenderedAuditMetadataItem(string Key, string Label, AuditMetadataKind Kind, string Value, bool? BooleanValue = null);

/// <summary>A withheld item: C14 adds its catalog <c>Key</c> and the stable <c>PolicyCode</c> (Label and Policy are deprecated English fallbacks).</summary>
public sealed record RenderedAuditWithheldItem(string Label, string Policy, string Key = "", string PolicyCode = "");

/// <summary>
/// A rendered event. C14: <c>DescriptionSource</c> is <see cref="AuditEventCatalog.CatalogDescriptionSource"/> (the description is the
/// catalog sentence; the client renders it from the action code) or <see cref="AuditEventCatalog.StoredEvidenceDescriptionSource"/>
/// (the description is the event's original stored text, immutable evidence shown unaltered as a labelled fallback).
/// </summary>
public sealed record RenderedAuditEvent(bool Recognized, string ActionLabel, string Description, IReadOnlyList<RenderedAuditMetadataItem> Metadata, IReadOnlyList<RenderedAuditWithheldItem> Withheld, string DescriptionSource = "Catalog");

/// <summary>
/// C8 M4-2 redaction catalog (AC-8 §6.3, owner decisions D8-67 and D8-67a). The audit explorer renders an event only through this
/// catalog: each action has a label, a description policy and an explicit metadata allowlist. Only allowlisted keys whose value
/// has the declared shape are rendered; listed sensitive keys appear as "withheld by policy" (label only, never the value or its
/// length); every other key is dropped. An action not in the catalog (forged or future) renders as the envelope only.
/// Shown: directory display names (form, team, user), structured codes, identifiers and counts. Withheld: free text (reasons,
/// notes, hints, approval references), field and group keys, field labels, option text, design diffs (counts only) and record
/// scopes. Matched and evaluated search counts never appear here (they are not in the business projection). Metadata keys are
/// matched case-insensitively because service-written events serialize with default (Pascal-case) names.
/// </summary>
public static partial class AuditEventCatalog
{
    public const string FreeTextPolicy = "Free text — withheld by policy (D8-67)";
    public const string DesignLabelPolicy = "Field or group key, label or option text — withheld by policy (D8-67a)";
    public const string DesignDiffPolicy = "Design or content change detail — withheld by policy (D8-67a)";
    public const string ScopePolicy = "Record content scope — withheld by policy (D8-67)";
    public const string ShapePolicy = "Value not in the expected form — withheld";

    /// <summary>C14: stable codes of the withheld policies above, by policy sentence.</summary>
    public static readonly IReadOnlyDictionary<string, string> PolicyCodes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [FreeTextPolicy] = "FREE_TEXT",
        [DesignLabelPolicy] = "DESIGN_LABEL",
        [DesignDiffPolicy] = "DESIGN_DIFF",
        [ScopePolicy] = "RECORD_SCOPE",
        [ShapePolicy] = "UNEXPECTED_SHAPE",
    };

    /// <summary>C14: the description is the catalog sentence (rendered by the client from the action code).</summary>
    public const string CatalogDescriptionSource = "Catalog";

    /// <summary>C14: the description is the event's original stored text (immutable evidence, shown as a marked fallback).</summary>
    public const string StoredEvidenceDescriptionSource = "StoredEvidence";

    public const string UnrecognizedLabel = "Unrecognized action";
    public const string UnrecognizedDescription = "This action is not in the redaction catalog, so only the event envelope is shown. It may be forged or written by a newer version.";

    // Built on first use, after every static rule field below has been initialized.
    private static readonly Lazy<Dictionary<string, AuditCatalogEntry>> Catalog = new(Build);

    public static IReadOnlyDictionary<string, AuditCatalogEntry> Entries => Catalog.Value;

    public static AuditCatalogEntry? Find(string action) => action is not null && Catalog.Value.TryGetValue(action, out var entry) ? entry : null;

    /// <summary>Label for a list row (never metadata).</summary>
    public static string LabelFor(string action) => Find(action)?.Label ?? UnrecognizedLabel;

    /// <summary>Renders an event for the detail view: catalog description, allowlisted metadata and withheld labels only.</summary>
    public static RenderedAuditEvent Render(AuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        var entry = Find(auditEvent.EventAction);
        if (entry is null)
        {
            return new RenderedAuditEvent(false, UnrecognizedLabel, UnrecognizedDescription, [], []);
        }

        var values = Flatten(auditEvent.EventMetadataJson);
        var shown = new List<RenderedAuditMetadataItem>();
        var withheld = new List<RenderedAuditWithheldItem>();
        foreach (var rule in entry.Shown)
        {
            if (!values.TryGetValue(rule.Key, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }

            if (Format(rule.Kind, value) is { } text)
            {
                shown.Add(new RenderedAuditMetadataItem(rule.Key, rule.Label, rule.Kind, text, value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null));
            }
            else
            {
                withheld.Add(new RenderedAuditWithheldItem(rule.Label, ShapePolicy, rule.Key, PolicyCodes[ShapePolicy]));
            }
        }

        foreach (var rule in entry.Withheld)
        {
            if (values.TryGetValue(rule.Key, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                withheld.Add(new RenderedAuditWithheldItem(rule.Label, rule.Policy, rule.Key, PolicyCodes[rule.Policy]));
            }
        }

        var stored = entry.DescriptionPolicy == AuditDescriptionPolicy.StoredSafe && entry.StoredDescriptionPattern is { } pattern && pattern.IsMatch(auditEvent.EventDescription ?? string.Empty);
        return new RenderedAuditEvent(true, entry.Label, stored ? auditEvent.EventDescription! : entry.Description, shown, withheld, stored ? StoredEvidenceDescriptionSource : CatalogDescriptionSource);
    }

    /// <summary>Top-level properties and, for nested objects, one level of "parent.child" paths; case-insensitive. Invalid JSON yields nothing.</summary>
    private static Dictionary<string, JsonElement> Flatten(string? json)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json) || json.Length > 65_536)
        {
            return values;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return values;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                values.TryAdd(property.Name, property.Value.Clone());
                if (property.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (var child in property.Value.EnumerateObject())
                    {
                        values.TryAdd(property.Name + "." + child.Name, child.Value.Clone());
                    }
                }
            }
        }
        catch (JsonException)
        {
            values.Clear();
        }

        return values;
    }

    [GeneratedRegex("^[0-9a-f]{16,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex HexPattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_ -]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex StatusPattern();

    [GeneratedRegex("^[A-Za-z0-9_.:/+-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    private static string? Format(AuditMetadataKind kind, JsonElement value)
    {
        switch (kind)
        {
            case AuditMetadataKind.Identifier:
                if (value.ValueKind == JsonValueKind.String && value.GetString() is { } id && (Guid.TryParseExact(id, "D", out _) || HexPattern().IsMatch(id)))
                {
                    return id;
                }

                return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number.ToString(CultureInfo.InvariantCulture) : null;
            case AuditMetadataKind.Count:
                if (value.ValueKind == JsonValueKind.Array)
                {
                    return value.GetArrayLength().ToString(CultureInfo.InvariantCulture);
                }

                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var count))
                {
                    return count.ToString(CultureInfo.InvariantCulture);
                }

                return value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed.ToString(CultureInfo.InvariantCulture) : null;
            case AuditMetadataKind.Status:
                if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    return value.GetBoolean() ? "Yes" : "No";
                }

                return value.ValueKind == JsonValueKind.String && value.GetString() is { } status && StatusPattern().IsMatch(status) ? status : null;
            case AuditMetadataKind.Code:
                if (value.ValueKind == JsonValueKind.String)
                {
                    if (value.GetString() is { } list && list.Contains(',', StringComparison.Ordinal))
                    {
                        // C14: a comma-separated list of codes (for example language codes), at most 10, each of the code shape.
                        var parts = list.Split(',', StringSplitOptions.TrimEntries);
                        return parts.Length <= 10 && parts.All(p => CodePattern().IsMatch(p)) ? string.Join(", ", parts) : null;
                    }

                    return value.GetString() is { } code && CodePattern().IsMatch(code) ? code : null;
                }

                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var numeric))
                {
                    return numeric.ToString(CultureInfo.InvariantCulture);
                }

                if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() is > 0 and <= 10)
                {
                    var codes = value.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String && e.GetString() is { } c && CodePattern().IsMatch(c) ? c : null).ToList();
                    return codes.Any(c => c is null) ? null : string.Join(", ", codes);
                }

                return null;
            case AuditMetadataKind.DirectoryName:
                return value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 200 } name && !name.Any(char.IsControl) ? name : null;
            default:
                return null;
        }
    }

    // ---- rule helpers ----

    private static AuditMetadataRule Id(string key, string label) => new(key, label, AuditMetadataKind.Identifier);

    private static AuditMetadataRule Count(string key, string label) => new(key, label, AuditMetadataKind.Count);

    private static AuditMetadataRule Status(string key, string label) => new(key, label, AuditMetadataKind.Status);

    private static AuditMetadataRule Code(string key, string label) => new(key, label, AuditMetadataKind.Code);

    private static AuditMetadataRule Name(string key, string label) => new(key, label, AuditMetadataKind.DirectoryName);

    private static AuditWithheldRule FreeText(string key, string label) => new(key, label, FreeTextPolicy);

    private static AuditWithheldRule DesignLabel(string key, string label) => new(key, label, DesignLabelPolicy);

    private static AuditWithheldRule DesignDiff(string key, string label) => new(key, label, DesignDiffPolicy);

    private static AuditWithheldRule Scope(string key, string label) => new(key, label, ScopePolicy);

    private static readonly AuditMetadataRule CommandId = Id("commandId", "Authority command");
    private static readonly AuditMetadataRule AuthorityCommandId = Id("authorityCommandId", "Authority command");
    private static readonly AuditMetadataRule ContentRevision = Count("contentRevision", "Content revision");
    private static readonly AuditMetadataRule OperationId = Id("operationId", "Content operation");
    private static readonly AuditMetadataRule Direction = Status("direction", "Direction");
    private static readonly AuditWithheldRule Reason = FreeText("reason", "Reason");
    private static readonly AuditWithheldRule ChangeReason = FreeText("changeReason", "Change reason");
    private static readonly AuditWithheldRule FieldKey = DesignLabel("fieldKey", "Field key");

    private static Dictionary<string, AuditCatalogEntry> Build()
    {
        var entries = new List<AuditCatalogEntry>();

        void Add(string action, string label, string description, AuditMetadataRule[] shown, AuditWithheldRule[]? withheld = null, Regex? storedPattern = null) =>
            entries.Add(new AuditCatalogEntry(action, label, description, storedPattern is null ? AuditDescriptionPolicy.Catalog : AuditDescriptionPolicy.StoredSafe, shown, withheld ?? [], storedPattern));

        // Form design
        Add(AuditActions.FormCreated, "Form created", "A form definition was registered with the Authorization Authority.", [CommandId]);
        Add(AuditActions.FormDraftUpdated, "Form draft changed", "The form's draft changed (layout saved, restored from a version, a field, repeating group or related list defined).",
            [Count("draftRevision", "Draft revision"), Count("elements", "Layout elements"), Count("fromVersionNumber", "Restored from version"), Id("childFormDefinitionId", "Child form"), Id("groupDefinitionId", "Repeating group"), Id("parentGroupDefinitionId", "Parent repeating group"),
                Code("dataType", "Data type"), Code("classification", "Classification"), Code("protectionMode", "Protection"), AuthorityCommandId, Code("optionSelectionMode", "Option selection"), Id("optionListId", "Option list")],
            [FieldKey, DesignLabel("groupKey", "Group key"), DesignLabel("key", "Related list key")]);
        Add(AuditActions.FormVersionPublished, "Form version published", "An immutable form version was published.", [Count("versionNumber", "Version"), Count("elements", "Layout elements"), Count("addedElements", "Elements added"), Count("removedElements", "Elements removed"), Count("behaviourChanges", "Behaviour changes"), Count("presentationChanges", "Presentation changes")], [ChangeReason]);
        Add(AuditActions.FormRenamed, "Form renamed", "The form's display name changed; identity, versions, records and permissions are unchanged.",
            [Name("previousFormDefinitionName", "Previous name"), Name("formDefinitionName", "New name"), Count("formDefinitionRevision", "Form revision"), Id("currentFormVersionId", "Current version")]);
        // C14 (requested by L-BE-FORMS): translations are designer presentation metadata; only language codes and counts are shown.
        Add(AuditActions.FormTranslationsPublished, "Form translations published", "A published form version's translations or source language changed; no translated text is recorded.",
            [Count("versionNumber", "Version"), Code("sourceLanguage", "Source language"), Code("previousSourceLanguage", "Previous source language"), Code("translationLanguages", "Translation languages"),
                Count("translationLanguageCount", "Translation languages (count)"), Count("translatedTextCount", "Translated texts"), Count("translatableTextCount", "Translatable texts"), Count("changedTranslationCount", "Changed translations")]);
        Add(AuditActions.FormDefinitionTranslationsUpdated, "Form name translations changed", "The translations of the form's name and description changed; no translated text is recorded.",
            [Code("languagesAdded", "Languages added"), Code("languagesChanged", "Languages changed"), Code("languagesRemoved", "Languages removed"), Code("previousNameSourceLanguage", "Previous name source language"),
                Code("nameSourceLanguage", "Name source language"), Count("nameTranslationsRevision", "Name translations revision")]);
        Add(AuditActions.FormVersionBehaviorChanged, "Form version behaviour changed", "Which published layout the form's records are viewed and edited with changed; no record, value or version changed.",
            [Code("previousVersionBehavior", "Previous behaviour"), Code("versionBehavior", "New behaviour"), Count("formDefinitionRevision", "Form revision"), Id("currentFormVersionId", "Current version")], [ChangeReason]);
        Add(AuditActions.FieldConfigurationChanged, "Field settings changed", "A field's catalog settings changed; its identity, key and type are unchanged.",
            [Code("dataType", "Data type"), Status("descriptionChanged", "Description changed"), Count("fieldDefinitionRevision", "Field revision"), Id("previousGroupDefinitionId", "Previous repeating group"), Id("groupDefinitionId", "Repeating group")],
            [FieldKey, DesignLabel("previousDisplayName", "Previous field label"), DesignLabel("newDisplayName", "New field label")]);
        // C16 (OD-AI-7, OD-AI-8): form archive and field lifecycle; no record, value, version or permission changes.
        Add(AuditActions.FormArchived, "Form archived", "The form was archived through the Authorization Authority: it takes no new records; existing records, versions and permissions are unchanged.",
            [Count("formDefinitionRevision", "Form revision"), AuthorityCommandId], [ChangeReason]);
        Add(AuditActions.FormUnarchived, "Form unarchived", "The form was returned to use through the Authorization Authority; records can be created again.",
            [Count("formDefinitionRevision", "Form revision"), AuthorityCommandId], [ChangeReason]);
        Add(AuditActions.FieldDeprecated, "Field deprecated", "A field was marked deprecated: it can still be placed but designers are warned; stored values are unchanged.",
            [Code("previousLifecycleStatus", "Previous lifecycle"), Code("lifecycleStatus", "New lifecycle"), Count("fieldDefinitionRevision", "Field revision")], [FieldKey, ChangeReason]);
        Add(AuditActions.FieldRetired, "Field retired", "A field was retired: new versions cannot place it; stored values, attachments and history are kept and its key is never reused.",
            [Code("previousLifecycleStatus", "Previous lifecycle"), Code("lifecycleStatus", "New lifecycle"), Count("fieldDefinitionRevision", "Field revision")], [FieldKey, ChangeReason]);
        Add(AuditActions.FieldReinstated, "Field reinstated", "A deprecated or retired field was made available again.",
            [Code("previousLifecycleStatus", "Previous lifecycle"), Code("lifecycleStatus", "New lifecycle"), Count("fieldDefinitionRevision", "Field revision")], [FieldKey, ChangeReason]);
        Add(AuditActions.FieldOptionsChanged, "Field options changed", "A field's dropdown options changed or were synchronized from a shared list; ids, keys and stored selections are unchanged.",
            [Count("changes", "Changes"), Count("added", "Options added"), Count("relabeled", "Options relabeled"), Count("deactivated", "Options deactivated"), Count("reactivated", "Options reactivated"),
                Id("optionListId", "Option list"), Count("optionListRevision", "Option list revision")],
            [FieldKey]);
        Add(AuditActions.OptionListChanged, "Shared option list changed", "A shared option list was created or changed; fields keep their own copies until they sync.",
            [Count("revision", "List revision"), Count("changes", "Changes"), Count("added", "Options added"), Count("deactivated", "Options deactivated"), Count("items", "Options")]);
        Add(AuditActions.FieldConceptChanged, "Field concept changed", "An organization field concept was created or changed, or a field was mapped to or unmapped from a concept; concepts confer no search or read permission.",
            [Code("conceptChange", "Change"), Code("conceptDataType", "Concept data type"), Id("fieldConceptId", "Concept"), Id("previousFieldConceptId", "Previous concept"), Count("fieldConceptRevision", "Concept revision"), Count("fieldDefinitionRevision", "Field revision")]);
        Add(AuditActions.FormVersionAuthorityRegistered, "Form version registered", "A published form version was registered with the Authorization Authority.", [Count("versionNumber", "Version"), Count("fields", "Fields"), Code("registrationSource", "Registered by")]);
        Add(AuditActions.FormVersionAuthorityRegistrationFailed, "Form version registration failed", "A published form version could not be registered with the Authorization Authority; field search on the form stays unavailable until it is.", [Count("versionNumber", "Version"), Count("fields", "Fields"), Code("registrationSource", "Registered by")], [Reason]);
        Add(AuditActions.FormVersionAuthorityPublicationAbandoned, "Unpublished version withdrawn from the Authority", "A version staged with the Authorization Authority was never published, so it was withdrawn; nothing was registered.", [Count("versionNumber", "Version"), Code("registrationSource", "Withdrawn by")], [Reason]);

        // Field protection and governance
        Add(AuditActions.FieldProtectionStrengthened, "Field protection strengthened", "A field's classification or protection was strengthened (audited migration).",
            [Code("previous.fieldClassification", "Previous classification"), Code("previous.fieldProtectionMode", "Previous protection"), Count("previous.protectionPolicyRevision", "Previous policy revision"),
                Code("classification", "Classification"), Code("protectionMode", "Protection"), Count("protectionPolicyRevision", "Policy revision"), AuthorityCommandId],
            [FieldKey, ChangeReason]);
        Add(AuditActions.FieldProtectionMigrationStarted, "Protection migration started", "A background migration of the field's existing values was queued.",
            [AuthorityCommandId, Direction, Count("totalRecordCount", "Records"), Count("totalValueCount", "Values"), Id("rollbackOfMigrationId", "Rolls back migration")]);
        Add(AuditActions.FieldValuesReprotected, "Field values encrypted", "Plaintext values of a field were re-sealed as ciphertext in a new accepted content revision.",
            [ContentRevision, OperationId, Count("convertedValueCount", "Values converted"), Direction]);
        Add(AuditActions.FieldValuesDeprotected, "Field values decrypted", "Encrypted values of a field were re-written as typed plaintext in a new accepted content revision.",
            [ContentRevision, OperationId, Count("convertedValueCount", "Values converted"), Direction]);
        Add(AuditActions.FieldProtectionMigrationRecordFailed, "Protection migration record failed", "A record could not be converted after bounded attempts; the field is not fully converted.",
            [Code("errorCode", "Error code"), Count("attempts", "Attempts")]);
        Add(AuditActions.FieldProtectionMigrationCompleted, "Protection migration completed", "The protection migration of a field completed.",
            [Count("totalRecordCount", "Records"), Count("totalValueCount", "Values"), Count("completedRecordCount", "Records completed"), Direction, Id("reconciliationId", "Reconciliation"), Id("attestationId", "Attestation"), Status("independentlyReconciled", "Independently reconciled")]);
        Add(AuditActions.FieldProtectionMigrationFailed, "Protection migration failed", "The protection migration of a field did not complete; the field is not claimed converted.",
            [Count("totalRecordCount", "Records"), Count("completedRecordCount", "Records completed"), Count("failedRecordCount", "Records failed"), Code("lastErrorCode", "Last error code"), Count("verifiedRemaining", "Verified remaining"),
                Count("unverified", "Unverified"), Count("remaining", "Remaining"), Direction, Status("state", "State"), Id("reconciliationId", "Reconciliation"), Id("attestationId", "Attestation")],
            [Reason]);
        Add(AuditActions.FieldProtectionMigrationRetried, "Protection migration retried", "Failed records of a protection migration were queued again.", [Count("requeued", "Records requeued"), Direction], [FreeText("retryReason", "Retry reason")]);
        Add(AuditActions.FieldProtectionReconciliationRequested, "Protection reconciliation requested", "A reconciliation of the field against the Authority's complete record population was queued.",
            [Direction, AuthorityCommandId, Id("reconciliationId", "Reconciliation"), Count("totalRecordCount", "Records"), Count("completedRecordCount", "Records completed"), Count("verifiedRecords", "Records verified")],
            [FreeText("requestReason", "Request reason")]);
        Add(AuditActions.FieldProtectionReconciliationAttested, "Protection reconciliation finished", "The Authority's reconciliation of a field finished; see the state for whether completion was attested (current versions only).",
            [Status("mode", "Mode"), Status("state", "State"), Id("attestationId", "Attestation"), Count("expectedRecordCount", "Expected records"), Count("compliantRecordCount", "Compliant records"), Count("oldFormRemainingRecordCount", "Records in the old form"),
                Count("quarantinedRecordCount", "Quarantined records"), Count("unverifiedRecordCount", "Unverified records"), Count("pendingCreationRecordCount", "Records pending creation"), Count("retainedHistoryRevisionCount", "Retained history revisions"),
                Count("businessOnlyRecordCount", "Records only in the application"), Count("businessMissingRecordCount", "Records missing in the application"), Count("decryptFailedValueCount", "Values that failed to decrypt")],
            [Reason]);
        Add(AuditActions.FieldDeclassified, "Field declassified", "A field was declassified by an organization administrator; it stays encrypted until a distinct administrator releases it.",
            [Code("previousClassification", "Previous classification"), Code("targetClassification", "New classification"), AuthorityCommandId, Count("protectionPolicyRevision", "Policy revision")],
            [FieldKey, ChangeReason, FreeText("approvalReference", "Approval reference")]);
        Add(AuditActions.FieldProtectionDowngraded, "Field encryption released", "A field was released from application encryption; a decryption migration was queued.",
            [Code("classification", "Classification"), AuthorityCommandId, Count("protectionPolicyRevision", "Policy revision"), Count("totalRecordCount", "Records"), Count("totalValueCount", "Values")],
            [FieldKey, ChangeReason]);
        Add(AuditActions.FieldProtectionDowngradeCancelled, "Encryption release cancelled", "An encryption release was cancelled; values already decrypted are re-encrypted by a rollback migration.",
            [AuthorityCommandId, Id("cancelledMigrationId", "Cancelled migration"), Code("exposureWindowStart", "Exposure window start"), Code("exposureWindowEnd", "Exposure window end"), Count("decryptedRecordsToReencrypt", "Records to re-encrypt")],
            [FieldKey, ChangeReason]);
        Add(AuditActions.OrganizationSecurityPolicyUpdated, "Data-protection policy changed", "The organization's data-protection policy was changed by an organization owner.",
            [Code("previous.minimumFieldClassification", "Previous minimum classification"), Status("previous.plaintextInternalFieldsPermitted", "Previously: plaintext Internal fields"), Status("previous.plaintextDowngradePermitted", "Previously: encryption release"),
                Status("previous.plaintextSearchPermitted", "Previously: plaintext search"), Code("minimumFieldClassification", "Minimum classification"), Status("plaintextInternalFieldsPermitted", "Plaintext Internal fields"),
                Status("plaintextDowngradePermitted", "Encryption release"), Status("plaintextSearchPermitted", "Plaintext search"), Status("loosened", "Loosened"), Count("revision", "Policy revision"), AuthorityCommandId]);
        Add(AuditActions.FieldSearchApproved, "Field search approved", "Plaintext value search was approved for a field.", [Code("operators", "Operators"), Code("approvalScope", "Approval scope")], [FreeText("approvalReference", "Approval reference")]);
        Add(AuditActions.FieldSearchWithdrawn, "Field search withdrawn", "A plaintext value search approval was withdrawn for a field.", [], [Reason]);
        Add(AuditActions.FieldSearchersChanged, "Field search access changed", "Who may search the form's fields changed.",
            [Count("grantUsers", "Users granted"), Count("grantTeams", "Teams granted"), Count("revokeUsers", "Users revoked"), Count("revokeTeams", "Teams revoked")]);
        Add(AuditActions.RecordExportersChanged, "Record export permission changed", "Who may export the form's records changed (users only; committed by the Authority).",
            [Count("grantUsers", "Users granted"), Count("revokeUsers", "Users revoked"), CommandId]);

        // Exports (Phase C12 WP2/WP3, WP-0 §3.10): ids, counts, codes and digests; never values, file names or predicates.
        Add(AuditActions.DataGovernanceGrantRequested, "Data-governance grant requested", "An organization owner asked for an independent data-governance approval of a full-organization or migration export.", [Id("dataGovernanceGrantId", "Data-governance grant"), Code("exportIntent", "Export intent"), Code("grantScopeKind", "Grant scope"), Id("formDefinitionId", "Form"), Id("targetOrganizationId", "Target organization"), Status("grantStatus", "Grant status")]);
        Add(AuditActions.DataGovernanceGrantApproved, "Data-governance grant approved", "A second owner or security administrator approved a data-governance grant; it gives no record access to the approver.", [Id("dataGovernanceGrantId", "Data-governance grant"), Code("exportIntent", "Export intent"), Code("grantScopeKind", "Grant scope"), Id("formDefinitionId", "Form"), Id("targetOrganizationId", "Target organization"), Status("grantStatus", "Grant status")]);
        Add(AuditActions.DataGovernanceGrantTargetApproved, "Data-governance grant approved by the target organization", "An owner of the target organization approved a cross-organization migration package.", [Id("dataGovernanceGrantId", "Data-governance grant"), Code("exportIntent", "Export intent"), Code("grantScopeKind", "Grant scope"), Id("formDefinitionId", "Form"), Id("targetOrganizationId", "Target organization"), Status("grantStatus", "Grant status")]);
        Add(AuditActions.DataGovernanceGrantRejected, "Data-governance grant rejected", "A data-governance grant was rejected.", [Id("dataGovernanceGrantId", "Data-governance grant"), Code("exportIntent", "Export intent"), Code("grantScopeKind", "Grant scope"), Id("formDefinitionId", "Form"), Id("targetOrganizationId", "Target organization"), Status("grantStatus", "Grant status")]);
        Add(AuditActions.DataGovernanceGrantWithdrawn, "Data-governance grant withdrawn", "The requester withdrew a data-governance grant.", [Id("dataGovernanceGrantId", "Data-governance grant"), Code("exportIntent", "Export intent"), Code("grantScopeKind", "Grant scope"), Id("formDefinitionId", "Form"), Id("targetOrganizationId", "Target organization"), Status("grantStatus", "Grant status")]);
        Add(AuditActions.DataGovernanceGrantRevoked, "Data-governance grant revoked", "A data-governance grant was revoked; an export it authorized can no longer be published or retrieved.", [Id("dataGovernanceGrantId", "Data-governance grant"), Code("exportIntent", "Export intent"), Code("grantScopeKind", "Grant scope"), Id("formDefinitionId", "Form"), Id("targetOrganizationId", "Target organization"), Status("grantStatus", "Grant status")]);
        Add(AuditActions.ExportRequested, "Export requested", "An export of the caller's authorized projection was authorized by the Authority and queued.",
            [Id("exportJobId", "Export job"), Code("exportFormat", "Format"), Code("scopeKind", "Scope kind"), Count("recordCount", "Records"), Id("scopeDigest", "Scope digest"), Id("recordSetDigest", "Record-set digest")]);
        Add(AuditActions.ExportRefused, "Export refused", "An export request was refused (one non-enumerating answer to the requester).",
            [Code("reasonCode", "Reason code"), Code("exportFormat", "Format"), Code("scopeKind", "Scope kind"), Id("requestDigest", "Request digest"), Count("requestedFormRecordIds", "Requested records")]);
        Add(AuditActions.ExportRecordIncluded, "Record included in export", "A verified record was written into an export artifact.",
            [Id("exportJobId", "Export job"), Count("attachmentVersionIds", "Document versions"), ContentRevision, OperationId]);
        Add(AuditActions.ExportGenerated, "Export generated", "An export was published: the Authority bound and signed its manifest.",
            [Id("exportJobId", "Export job"), Count("recordCount", "Records"), Count("documentCount", "Documents"), Count("withheldDocumentCount", "Documents withheld"), Count("partCount", "Parts"), Id("manifestSha256", "Manifest SHA-256")]);
        Add(AuditActions.ExportInvalidated, "Export invalidated", "An export was invalidated (access, scope or content changed, or the artifact failed verification).",
            [Id("exportJobId", "Export job"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.ExportCancelled, "Export cancelled", "The requester cancelled an export; the Authority revoked its authorization.", [Id("exportJobId", "Export job")]);
        Add(AuditActions.ExportFailed, "Export failed", "An export failed.", [Id("exportJobId", "Export job"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.ExportDownloadStarted, "Export download started", "An authorized export download passed every verification and started streaming.",
            [Id("exportJobId", "Export job"), Id("downloadAuthorizationId", "Download authorization"), Id("manifestSha256", "Manifest SHA-256")]);
        Add(AuditActions.ExportDownloaded, "Export download completed", "The server finished streaming an export download (not proof that the client saved it).",
            [Id("exportJobId", "Export job"), Id("downloadAuthorizationId", "Download authorization")]);
        Add(AuditActions.ExportDownloadFailed, "Export download stopped", "An export download was refused or stopped by a re-check or a verification failure.",
            [Id("exportJobId", "Export job"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.ExportExpired, "Export expired", "An export reached its expiry or generation deadline; its authorization was revoked and its parts are purged.",
            [Id("exportJobId", "Export job"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.RecordImportersChanged, "Record import permission changed", "Who may import records into the form changed (users only; committed by the Authority).",
            [Count("grantUsers", "Users granted"), Count("revokeUsers", "Users revoked"), CommandId]);
        // Imports (Phase C13 WP2/WP3, WP-0 §3.12): ids, counts, codes and digests; never source values, headers or file names.
        Add(AuditActions.ImportSubmitted, "Import submitted", "An import job was created for a target form.", [Id("importJobId", "Import job")]);
        Add(AuditActions.ImportSourceUploaded, "Import source uploaded", "The import source was uploaded, encrypted at rest and identified.", [Id("importJobId", "Import job"), Code("sourceFormat", "Format"), Count("partCount", "Parts"), Count("sourceBytes", "Bytes"), Id("partsDigest", "Parts digest")]);
        Add(AuditActions.ImportSourceRejected, "Import source rejected", "The import source was refused (scan, format or limit).", [Id("importJobId", "Import job"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.ImportDryRunCompleted, "Import dry run completed", "A no-write dry run validated the import source against the target form.",
            [Id("importJobId", "Import job"), Count("itemCount", "Items"), Count("validItemCount", "Valid items"), Count("errorItemCount", "Items with errors"), Count("excludedItemCount", "Excluded items"), Count("documentEntryCount", "Documents"), Id("dryRunDigest", "Dry-run digest"), Status("reviewRequired", "Review required")]);
        Add(AuditActions.ImportDuplicatesResolved, "Import duplicates resolved", "The importer chose explicitly how each duplicate collision group is handled.", [Id("importJobId", "Import job"), Count("excludedGroupCount", "Groups excluded"), Count("importedGroupCount", "Groups imported as new")]);
        Add(AuditActions.ImportApproved, "Import approved", "The importer approved the dry run with step-up; the Authority bound the approved item set.", [Id("importJobId", "Import job"), Id("importAuthorizationId", "Import authorization"), Count("approvedItemCount", "Approved items"), Id("dryRunDigest", "Dry-run digest")]);
        Add(AuditActions.ImportSessionRebound, "Import session rebound", "The import authorization was rebound to the importer's new session with step-up.", [Id("importJobId", "Import job"), Id("importAuthorizationId", "Import authorization")]);
        Add(AuditActions.ImportResumed, "Import resumed", "Processing of an import resumed from its last committed item.", [Id("importJobId", "Import job"), Id("idempotencyKeyDigest", "Idempotency key digest")]);
        Add(AuditActions.ImportRetried, "Import retried", "A refused registration batch was retried under the next attempt number.", [Id("importJobId", "Import job"), Count("attemptNumber", "Attempt"), Id("idempotencyKeyDigest", "Idempotency key digest")]);
        Add(AuditActions.ImportPaused, "Import paused", "Processing of an import paused (retryable).", [Id("importJobId", "Import job"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.ImportStale, "Import stale", "The target form version or layout changed; the import needs a new dry run and approval.", [Id("importJobId", "Import job"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.ImportDocumentRejected, "Import document rejected", "A document version of an import was rejected by the document pipeline and is never visible.", [Id("importJobId", "Import job"), Id("formRecordId", "Record"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.ImportCompleted, "Import completed", "Every approved item of the import was committed (Authority evidence).", [Id("importJobId", "Import job"), Count("committedItemCount", "Committed items")]);
        Add(AuditActions.ImportPartiallyCompleted, "Import partially completed", "The import ended with per-item data errors or rejected documents (Authority evidence).",
            [Id("importJobId", "Import job"), Count("committedItemCount", "Committed items"), Count("dataErrorItemCount", "Items with data errors"), Count("rejectedDocumentCount", "Rejected documents")]);
        Add(AuditActions.ImportFailed, "Import failed", "The import stopped on a security, integrity, permission or Authority failure.", [Id("importJobId", "Import job"), Code("reasonCode", "Reason code"), Count("committedItemCount", "Committed items")]);
        Add(AuditActions.ImportCancelled, "Import cancelled", "The importer cancelled the import; the Authority revoked its authorization.", [Id("importJobId", "Import job"), Count("committedItemCount", "Committed items")]);
        Add(AuditActions.ImportQuarantined, "Import quarantined", "The import stopped on an integrity incident.", [Id("importJobId", "Import job"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.ImportExpired, "Import expired", "The sweeper revoked an expired or abandoned import authorization.", [Id("importJobId", "Import job"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.ImportArtifactsErased, "Import artifacts erased", "Source parts, reports and the sealed job seed were deleted and their keys erased.", [Id("importJobId", "Import job"), Count("partCount", "Parts")]);
        Add(AuditActions.ImportOutcomesReconciled, "Import outcomes reconciled", "An import that ended without readable Authority evidence had its row outcomes and counts derived from the Authority's evidence afterwards.",
            [Id("importJobId", "Import job"), Count("correctedRowCount", "Rows corrected"), Count("committedItemCount", "Committed items"), Count("registeredOnlyItemCount", "Registered only"), Count("notStartedItemCount", "Not started"),
                Status("reportRegenerated", "Report regenerated")]);
        // C-221 (owner condition on the duplicate-ledger residual: observable and auditable): an ended import whose outcomes or duplicate ledger
        // stay unreconciled keeps holding its source keys for other imports; this event names the job and the condition, never values.
        Add(AuditActions.ImportReconciliationUnresolved, "Import reconciliation unresolved", "An ended import's outcomes or duplicate ledger could not be reconciled from the Authority's evidence; its source record keys stay held for other imports until it is reconciled or an operator resolves it (Phase C16).",
            [Id("importJobId", "Import job"), Code("conditionCode", "Condition"), Count("attemptCount", "Attempts")]);
        // Phase C16 (C13 WP-0 §18 R4, R14): two-person import operator approvals decided by the Authority; ids, codes and counts only.
        Add(AuditActions.ImportOperatorApprovalRequested, "Import operator approval requested", "A Security Administrator or Organization Owner requested a two-person approval to release an ended import's source keys or to rotate the duplicate-ledger MAC key.",
            [Id("importOperatorApprovalId", "Operator approval"), Code("operatorAction", "Operator action"), Id("importJobId", "Import job"), Count("expectedMacKeyVersion", "Current MAC key version")], [ChangeReason]);
        Add(AuditActions.ImportOperatorApprovalApproved, "Import operator approval approved", "A second Security Administrator or Organization Owner approved an import operator action.",
            [Id("importOperatorApprovalId", "Operator approval"), Code("operatorAction", "Operator action"), Id("importJobId", "Import job")]);
        Add(AuditActions.ImportOperatorApprovalRejected, "Import operator approval rejected", "A second Security Administrator or Organization Owner rejected an import operator action.",
            [Id("importOperatorApprovalId", "Operator approval"), Code("operatorAction", "Operator action"), Id("importJobId", "Import job")]);
        Add(AuditActions.ImportOperatorApprovalWithdrawn, "Import operator approval withdrawn", "The requester withdrew an import operator approval.",
            [Id("importOperatorApprovalId", "Operator approval"), Code("operatorAction", "Operator action"), Id("importJobId", "Import job")]);
        Add(AuditActions.ImportSourceKeysReleased, "Import source keys released", "An approved operator release of an ended import was executed from the Authority's evidence only: ledger entries were written for the records the Authority shows imported, and the import no longer holds its source keys.",
            [Id("importJobId", "Import job"), Id("importOperatorApprovalId", "Operator approval"), Count("committedItemCount", "Committed items"), Count("ledgerEntryCount", "Ledger entries"),
                Count("committedWithoutStoredKeyCount", "Committed items without a stored key"), Status("reconciliationStopped", "Reconciliation had stopped")]);
        Add(AuditActions.ImportMacKeyRotated, "Import MAC key rotated", "An approved rotation created the organization's next duplicate-ledger MAC key version and made it current; earlier versions are kept while ledger entries use them.",
            [Id("importOperatorApprovalId", "Operator approval"), Count("previousMacKeyVersion", "Previous key version"), Count("newMacKeyVersion", "New key version")], [ChangeReason]);
        Add(AuditActions.RecordRegistrationAbandoned, "Record registration abandoned", "The Authority abandoned a record registration that never received accepted content; its list slot was freed and a later resumption is refused.",
            [CommandId, Code("reasonCode", "Reason code"), Status("childLinkRemoved", "Child list slot freed")]);
        Add(AuditActions.ImportReportDownloaded, "Import report downloaded", "The importer downloaded an import report.", [Id("importJobId", "Import job"), Code("reportKind", "Report kind")]);

        // Phase C17 (OD-AI-15/16): migration imports (identifiers, counts, codes and digests only).
        AuditMetadataRule MigrationJob() => Id("migrationImportJobId", "Migration import");
        Add(AuditActions.MigrationImportSubmitted, "Migration import created", "A migration import of a signed package was created.", [MigrationJob()]);
        Add(AuditActions.MigrationImportVerified, "Migration package verified", "The package's signature, manifest, entries and organization binding were verified; the signature confers no permission.",
            [MigrationJob(), Id("sourceOrganizationId", "Source organization"), Status("crossOrganization", "Cross-organization"), Code("packageIntent", "Package intent"), Id("manifestSha256", "Manifest SHA-256"), Count("formCount", "Forms"), Count("recordCount", "Records")]);
        Add(AuditActions.MigrationImportMappingApproved, "Migration identity mapping approved", "The Authority approved the identity mapping of a migration import (step-up); owner mappings are applied later as ordinary ownership transfers.",
            [MigrationJob(), Id("mappingDigest", "Mapping digest"), Count("mappedTargetCount", "Mapped principals"), Count("ownerMappingCount", "Owner mappings"), Count("ignoredClaimCount", "Ignored claims")]);
        AuditMetadataRule[] ended = [MigrationJob(), Count("formCount", "Forms"), Count("versionCount", "Versions"), Count("recordCount", "Records"), Count("revisionCount", "Revisions"), Count("ownerCount", "Owners applied"), Count("failedCount", "Not imported"), Count("skippedDocumentCount", "Documents not imported")];
        Add(AuditActions.MigrationImportCompleted, "Migration import completed", "Every form, version, record and approved owner of the package was imported through the normal paths.", ended);
        Add(AuditActions.MigrationImportPartiallyCompleted, "Migration import partially completed", "The migration import ended; some records or owners were refused by the normal paths and are reported.", ended);
        Add(AuditActions.MigrationImportFailed, "Migration import failed", "The migration package was refused.", [MigrationJob(), Code("reasonCode", "Reason code")]);
        Add(AuditActions.MigrationImportCancelled, "Migration import cancelled", "The migration import was cancelled; nothing committed was rolled back.", [MigrationJob()]);
        Add(AuditActions.RecordRevisionImported, "Record revisions imported", "Content revisions were committed by the importer from a migration package; the original actor and time are kept as provenance only.",
            [MigrationJob(), Count("revisionCount", "Revisions"), Id("sourceOrganizationId", "Source organization")]);
        Add(AuditActions.FormAccessGranted, "Form access granted", "A user or team may now create records with the form (committed by the Authority).", [Code("subjectKind", "Principal kind"), Id("subjectId", "Principal"), CommandId], [ChangeReason]);
        Add(AuditActions.FormAccessRevoked, "Form access revoked", "A user or team may no longer create records with the form (committed by the Authority).", [Code("subjectKind", "Principal kind"), Id("subjectId", "Principal"), CommandId], [ChangeReason]);

        // Records
        Add(AuditActions.RecordCreated, "Record created", "A record was registered with the Authorization Authority.", [CommandId, Count("authorizationRevision", "Authorization revision"), Id("importJobId", "Import job")], [DesignDiff("groupChanges", "Repeating group changes")]);
        Add(AuditActions.RecordViewed, "Record viewed", "A verified record was read.", [Status("complete", "Complete projection"), ContentRevision]);
        Add(AuditActions.RecordUpdated, "Record edited", "A new accepted content revision of the record was committed.",
            [ContentRevision, Status("complete", "Complete projection"), Status("editBasis", "Edit basis"), Status("sharedEdit", "Shared edit")],
            [DesignLabel("changedFieldKeys", "Changed fields"), DesignDiff("detail", "Change detail")]);
        var lifecycle = LifecycleDescription();
        foreach (var (action, label) in new[] { (AuditActions.RecordSubmitted, "Record submitted"), (AuditActions.RecordReopened, "Record reopened"), (AuditActions.RecordArchived, "Record archived"), (AuditActions.RecordUnarchived, "Record unarchived") })
        {
            Add(action, label, "The record's status changed.", [Status("transition", "Transition"), Status("fromStatus", "From"), Status("toStatus", "To"), ContentRevision, OperationId], [Reason], lifecycle);
        }

        Add(AuditActions.RecordLifecycleDenied, "Record status change refused", "A record status change was refused.", [Status("transition", "Transition"), Code("code", "Refusal code")]);
        Add(AuditActions.RecordVersionViewed, "Earlier record version viewed", "An earlier verified version of the record was opened read-only.",
            [Count("viewedContentRevision", "Viewed revision"), OperationId, Count("currentContentRevision", "Current revision")]);
        Add(AuditActions.RecordVersionRestored, "Earlier record version restored", "An earlier version of the record was restored as a new revision.",
            [ContentRevision, OperationId, Count("sourceContentRevision", "Restored from revision"), Id("sourceOperationId", "Restored from operation"), Status("plaintextAcknowledged", "Plaintext acknowledged"),
                Status("partialRestore", "Part of the version restored"), Count("restoredDocumentCount", "Documents restored")],
            [DesignLabel("changedFieldKeys", "Changed fields"), DesignLabel("clearedFieldKeys", "Cleared fields"), DesignLabel("excludedFieldKeys", "Fields left out"), DesignDiff("groupChanges", "Repeating group changes"), Reason], RestoreDescription());
        Add(AuditActions.ChildRecordLinked, "Child record linked", "A child record was created and linked to a parent record.", [CommandId, Id("importJobId", "Import job")], [DesignLabel("relationship", "Related list key")]);
        Add(AuditActions.ChildRecordUnlinked, "Child record unlinked", "A child record was unlinked from its parent; its data is retained.", [CommandId], [Reason]);
        Add(AuditActions.RecordAccessGranted, "Record shared", "A field-scoped share was committed by the Authority.", [Code("role", "Access role"), Id("recipientUserId", "Recipient user"), Id("recipientTeamId", "Recipient team"), CommandId], [Scope("fieldKeys", "Shared fields")]);
        Add(AuditActions.RecordAccessRevoked, "Record share revoked", "A share was revoked at the Authority barrier.", [CommandId]);
        Add(AuditActions.RecordOwnershipTransferred, "Record ownership transferred", "The record's owner changed.", [CommandId], [Reason]);
        Add(AuditActions.AccessDenied, "Access denied", "An operation was refused.", [Code("code", "Refusal code")]);
        // Phase C15 (CLAUDE.md §4C.5): record access challenges; policy versions, lifetimes, expiry times and refusal codes only (never the secret).
        Add(AuditActions.RecordChallengeEnabled, "Record challenge enabled", "The record's owner enabled a passphrase challenge at the Authority; every unlock was revoked.",
            [Count("challengePolicyVersion", "Challenge policy version"), Count("unlockLifetimeMinutes", "Unlock lifetime (minutes)")]);
        Add(AuditActions.RecordChallengeRotated, "Record challenge passphrase changed", "The record's owner changed the challenge passphrase at the Authority; every unlock was revoked.",
            [Count("challengePolicyVersion", "Challenge policy version"), Count("unlockLifetimeMinutes", "Unlock lifetime (minutes)")]);
        Add(AuditActions.RecordChallengeDisabled, "Record challenge disabled", "The record's owner disabled the passphrase challenge at the Authority; every unlock was revoked.",
            [Count("challengePolicyVersion", "Challenge policy version"), Count("unlockLifetimeMinutes", "Unlock lifetime (minutes)")]);
        Add(AuditActions.RecordUnlocksRevoked, "Record unlocks revoked", "The record's owner revoked every current unlock of the record at the Authority.", [Count("challengePolicyVersion", "Challenge policy version")]);
        Add(AuditActions.RecordUnlockSucceeded, "Record unlocked", "The Authority verified the record's passphrase and unlocked the record for this user's session.", [Code("unlockExpiresOn", "Unlock expires")]);
        Add(AuditActions.RecordUnlockFailed, "Record unlock refused", "The Authority refused an attempt to unlock the record (wrong passphrase or attempts locked out).", [Code("code", "Refusal code")]);
        // Phase C15 outstanding: record security policies and passphrase recovery (identifiers, statuses, values and revisions only).
        Add(AuditActions.RecordSecurityPolicyUpdated, "Form record security policy changed", "A designer changed the form's record security policy at the Authority (passphrase requirement and discovery mode).",
            [Id("formDefinitionId", "Form"), Status("challengeRequirement", "Passphrase requirement"), Status("discoveryMode", "Discovery mode"), Count("policyRevision", "Policy revision")]);
        Add(AuditActions.OrganizationRecordSecurityPolicyUpdated, "Organization record security minimum changed", "An organization owner changed the organization's record security minimum at the Authority.",
            [Status("challengeRequirement", "Passphrase requirement"), Status("discoveryMode", "Discovery mode"), Count("policyRevision", "Policy revision")]);
        Add(AuditActions.RecordChallengeRecoveryRequested, "Passphrase recovery requested", "The record's owner asked for a dual-control recovery of a lost passphrase.",
            [Id("recoveryRequestId", "Recovery request"), Status("recoveryStatus", "Recovery status")]);
        Add(AuditActions.RecordChallengeRecoveryApproved, "Passphrase recovery approved", "An organization owner or security administrator approved the passphrase recovery; the requester may set a new passphrase once within 30 minutes.",
            [Id("recoveryRequestId", "Recovery request"), Status("recoveryStatus", "Recovery status")]);
        Add(AuditActions.RecordChallengeRecoveryRejected, "Passphrase recovery rejected", "An organization owner or security administrator rejected the passphrase recovery.",
            [Id("recoveryRequestId", "Recovery request"), Status("recoveryStatus", "Recovery status")]);
        Add(AuditActions.RecordChallengeRecoveryWithdrawn, "Passphrase recovery withdrawn", "The requester withdrew the passphrase recovery request.",
            [Id("recoveryRequestId", "Recovery request"), Status("recoveryStatus", "Recovery status")]);
        Add(AuditActions.RecordChallengeRecoveryCompleted, "Passphrase recovery completed", "The requester set a new passphrase through the approved recovery; every unlock was revoked.",
            [Id("recoveryRequestId", "Recovery request"), Count("challengePolicyVersion", "Challenge policy version")]);
        Add(AuditActions.AccessRequestSubmitted, "Access requested", "A member asked for more access to a record they can discover.", [Code("requestedRole", "Requested role"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.AccessRequestCancelled, "Access request cancelled", "The requester cancelled their access request.", []);
        Add(AuditActions.AccessRequestDeclined, "Access request declined", "An owner or access manager declined an access request.", []);
        Add(AuditActions.AccessRequestFulfilled, "Access request fulfilled", "An access request was fulfilled by a share committed by the Authority.", [CommandId, Id("recordShareId", "Share"), Id("approverUserId", "Approver")]);

        // Documents
        Add(AuditActions.DocumentUploadStarted, "Upload started", "An upload session was opened.", [Count("sizeBytes", "Size (bytes)"), Count("chunkCount", "Chunks")]);
        Add(AuditActions.DocumentProcessed, "Document processed", "A document was scanned clean and encrypted and awaits its manifest commit.",
            [Code("scanner", "Scanner"), Count("versionNumber", "Version"), Code("detectedContentType", "Detected content type"), Count("plaintextSizeBytes", "Size (bytes)")]);
        Add(AuditActions.DocumentRejected, "Document rejected", "A document was rejected (malware scanner verdict or expired upload session).",
            [Code("verdict", "Verdict"), Code("scanner", "Scanner"), Code("signature", "Detection"), Count("receivedBytes", "Bytes received")], [Reason]);
        Add(AuditActions.DocumentReady, "Document added", "A document version was committed into the record manifest.", [Count("versionNumber", "Version"), ContentRevision]);
        Add(AuditActions.DocumentDownloaded, "Document downloaded", "An authorized document download was released.", [Id("fileAttachmentId", "Document"), Count("versionNumber", "Version")]);
        Add(AuditActions.DocumentDownloadFailed, "Document download stopped", "A streaming download stopped before the server finished sending: the Authority re-check no longer released the document (CONS-23), or the client disconnected.",
            [Id("fileAttachmentId", "Document"), Count("versionNumber", "Version"), Code("reasonCode", "Reason code")]);
        Add(AuditActions.DocumentDownloadCompleted, "Document download sent", "The server finished sending the document to the client. This does not show that the client saved or opened it.", [Id("fileAttachmentId", "Document"), Count("versionNumber", "Version")]);
        Add(AuditActions.DocumentRemoved, "Document removed", "A document was removed from the accepted content; its bytes are retained.", [ContentRevision], [Reason]);

        // Governance and membership
        Add(AuditActions.SecurityAdministratorAppointed, "Security Administrator appointed", "A member was appointed Security Administrator.", [], [Reason]);
        Add(AuditActions.SecurityAdministratorRemoved, "Security Administrator removed", "A member's Security Administrator role was removed.", [], [Reason]);
        Add(AuditActions.SecurityAuditorAppointed, "Security Auditor appointed", "A member was appointed Security Auditor.", [Code("reasonCode", "Reason code")]);
        Add(AuditActions.SecurityAuditorRemoved, "Security Auditor removed", "A member's Security Auditor role was removed.", [Code("reasonCode", "Reason code")]);
        Add(AuditActions.OrganizationRoleGranted, "Organization role granted", "An organization role was granted (committed by the Authority).", [Code("roleName", "Role"), CommandId], [Reason]);
        Add(AuditActions.OrganizationRoleRevoked, "Organization role revoked", "An organization role was revoked (committed by the Authority).", [Code("roleName", "Role"), CommandId], [Reason]);
        Add(AuditActions.OrganizationOwnerChangeProposed, "Owner change proposed", "An organization owner change was proposed and needs a second owner.", [Code("change", "Change"), Id("proposalId", "Proposal"), CommandId], [Reason]);
        Add(AuditActions.MembershipDisabled, "Membership disabled", "A membership was disabled; sessions were revoked and roles and shares kept.", [CommandId], [Reason]);
        Add(AuditActions.MembershipEnabled, "Membership re-enabled", "A membership was re-enabled.", [CommandId], [Reason]);
        Add(AuditActions.MembershipRequested, "Membership requested", "A membership was requested and awaits two operator approvals.",
            [Id("requestId", "Request"), Code("initialRole", "Initial role"), CommandId, Code("subjectIdentifier", "Identity subject")], [Reason]);
        Add(AuditActions.MembershipRequestCancelled, "Membership request cancelled", "A pending membership request was cancelled.", [Id("requestId", "Request"), CommandId], [Reason]);
        Add(AuditActions.MembershipRequestReplaced, "Membership request edited", "A pending membership request was replaced by a new request awaiting two operator approvals.",
            [Id("originalRequestId", "Original request"), Id("replacementRequestId", "Replacement request"), Code("initialRole", "Initial role"), CommandId]);
        Add(AuditActions.UserProfileUpdated, "Profile updated", "A member's profile was updated.", [Code("changedFields", "Changed profile fields"), Count("revision", "Profile revision"), Status("self", "Own profile")]);
        Add(AuditActions.TeamRenamed, "Team renamed", "A team's display label changed; Authority membership is unchanged.", [Name("previousTeamName", "Previous name"), Name("teamName", "New name")]);
        Add(AuditActions.TeamMembershipReconciliationFailed, "Team membership reconciliation failed", "A team membership command could not be reconciled with the Authority.",
            [Id("authorityCommandOperationId", "Operation"), Code("failureCode", "Failure code"), Code("commandKind", "Command kind"), Id("initiatedByUserId", "Initiated by"), Id("memberUserId", "Member"), Id("securityCommandId", "Authority command")]);
        Add(AuditActions.TeamMembershipProjectionDrift, "Team roster corrected", "The team roster differed from the Authority at the same membership revision and was corrected to the Authority state.",
            [Id("authorityCommandOperationId", "Operation"), Id("initiatedByUserId", "Initiated by"), Id("memberUserId", "Member"), Count("effectiveMembershipRevision", "Membership revision"), Status("effectiveMember", "Member at that revision")]);
        Add(AuditActions.TeamMembershipOperationRechecked, "Team membership operation rechecked", "A team membership operation was checked again; no command was submitted.",
            [Id("authorityCommandOperationId", "Operation"), Status("previousOperationState", "Previous state"), Code("previousErrorCode", "Previous error code")]);
        Add(AuditActions.TeamMembershipOperationReviewed, "Team membership failure reviewed", "A team membership operation failure was reviewed by an administrator.",
            [Id("authorityCommandOperationId", "Operation"), Status("operationState", "State"), Code("errorCode", "Error code"), Status("lateCommitDetected", "Late commit detected")]);

        // Organization settings and preferences
        Add(AuditActions.OrganizationLogoUploaded, "Organization logo uploaded", "The organization logo was uploaded.", [Count("revision", "Branding revision"), Count("logoSizeBytes", "Size (bytes)"), Id("logoSha256", "Logo SHA-256")]);
        Add(AuditActions.OrganizationLogoReplaced, "Organization logo replaced", "The organization logo was replaced.", [Count("revision", "Branding revision"), Count("logoSizeBytes", "Size (bytes)"), Id("logoSha256", "Logo SHA-256")]);
        Add(AuditActions.OrganizationSettingsUpdated, "Organization settings changed", "The organization's regional defaults or branding changed.",
            [Count("revision", "Settings revision"), Code("previous.defaultCountryCode", "Previous country"), Code("previous.defaultIanaTimeZoneId", "Previous time zone"), Code("previous.defaultLanguageCode", "Previous language"),
                Code("previous.defaultDateFormatPresetKey", "Previous date format"), Code("previous.defaultNumberFormatPresetKey", "Previous number format"), Code("current.defaultCountryCode", "Country"),
                Code("current.defaultIanaTimeZoneId", "Time zone"), Code("current.defaultLanguageCode", "Language"), Code("current.defaultDateFormatPresetKey", "Date format"), Code("current.defaultNumberFormatPresetKey", "Number format"),
                Code("previous.defaultRegionCode", "Previous region"), Code("current.defaultRegionCode", "Region")],
            [Reason]);

        // Phase C16 (OD-AI-9, PG-067): retention, legal holds and the two-person purge workflow; reasons are withheld (free text).
        Add(AuditActions.RetentionPolicyUpdated, "Retention policy changed", "An organization owner changed a retention period; nothing is deleted until a purge is proposed and approved.",
            [Code("retentionCategoryName", "Retention category"), Count("retentionPeriodDays", "Retention period (days)"), Status("isPolicyEnabled", "Policy enabled"), Count("policyRevision", "Policy revision")]);
        Add(AuditActions.LegalHoldPlaced, "Legal hold placed", "A legal hold was placed; nothing in its scope can be purged while it is active.",
            [Code("holdScopeName", "Hold scope"), Id("legalHoldId", "Legal hold")]);
        Add(AuditActions.LegalHoldReleased, "Legal hold released", "A legal hold was released.", [Code("holdScopeName", "Hold scope"), Id("legalHoldId", "Legal hold")]);
        Add(AuditActions.RetentionPurgeProposed, "Purge proposed", "An administrator proposed a retention purge; a different administrator must approve it.",
            [Id("retentionPurgeProposalId", "Purge proposal"), Code("proposalScopeName", "Purge scope"), Count("categoryCount", "Categories"), Count("estimatedItemCount", "Eligible items")]);
        Add(AuditActions.RetentionPurgeApproved, "Purge approved", "A second administrator approved the retention purge with step-up; the worker disposes the eligible items.",
            [Id("retentionPurgeProposalId", "Purge proposal"), Id("retentionPurgeRunId", "Purge run")]);
        Add(AuditActions.RetentionPurgeRejected, "Purge rejected", "A second administrator rejected the retention purge; nothing was deleted.", [Id("retentionPurgeProposalId", "Purge proposal")]);
        Add(AuditActions.RetentionPurgeWithdrawn, "Purge withdrawn", "The proposer withdrew the retention purge; nothing was deleted.", [Id("retentionPurgeProposalId", "Purge proposal")]);
        Add(AuditActions.RetentionPurgeCompleted, "Purge completed", "The retention worker finished a purge run; the disposition report lists each outcome.",
            [Id("retentionPurgeRunId", "Purge run"), Count("deletedCount", "Deleted"), Count("retainedByLegalHoldCount", "Retained by legal hold"), Count("manualReviewCount", "Needs manual review")]);

        // Phase C14b (WP-0 §3.8): organization catalogue availability, list defaults, dependencies and affinities. Codes, ids, counts and
        // Authority head revisions only; the owner's reason is withheld (free text); never record values or labels.
        foreach (var (action, label, description) in new[]
                 {
                     (AuditActions.OrganizationCatalogOptionDisabled, "Catalogue option disabled", "The organization disabled a catalogue option for new selections; stored values and published versions are unchanged."),
                     (AuditActions.OrganizationCatalogOptionEnabled, "Catalogue option enabled", "The organization enabled a catalogue option again for new selections."),
                 })
        {
            Add(action, label, description,
                [Code("catalogTypeKey", "Catalogue type"), Id("catalogOptionId", "Catalogue option"), Code("catalogOptionKey", "Option key"), Count("catalogHeadRevision", "Catalogue head revision"), AuthorityCommandId],
                [Reason]);
        }

        Add(AuditActions.OrganizationOptionPolicyUpdated, "Catalogue availability changed", "The organization changed which catalogue options are available for new selections; stored values and published versions are unchanged.",
            [Code("catalogTypeKey", "Catalogue type"), Count("changedOptionCount", "Options changed"), Count("enabledOptionCount", "Options enabled"), Count("disabledOptionCount", "Options disabled"),
                Status("defaultReplaced", "Default replaced"), Count("catalogHeadRevision", "Catalogue head revision"), AuthorityCommandId],
            [Reason]);
        Add(AuditActions.OrganizationListDefaultChanged, "List default changed", "The organization's default option of a list changed; stored values are unchanged.",
            [Id("optionListId", "Option list"), Id("previousDefaultOptionListItemId", "Previous default option"), Id("defaultOptionListItemId", "Default option"), Status("isListEnabled", "List enabled"),
                Count("organizationDefaultsHeadRevision", "Organization defaults head revision"), AuthorityCommandId],
            [Reason]);
        Add(AuditActions.OrganizationListDependencyUpdated, "List dependencies changed", "The organization's own dependent-list associations changed; global associations and stored values are unchanged.",
            [Id("parentOptionListId", "Parent list"), Id("childOptionListId", "Child list"), Count("addedDependencyCount", "Associations added"), Count("removedDependencyCount", "Associations removed"),
                Count("reorderedDependencyCount", "Associations reordered"), Count("catalogHeadRevision", "Catalogue head revision"), AuthorityCommandId],
            [Reason]);
        Add(AuditActions.OrganizationOptionAffinityUpdated, "Option affinities changed", "The organization's geographic affinity overrides changed; only the order of choices is affected.",
            [Code("catalogTypeKey", "Catalogue type"), Count("addedAffinityCount", "Affinities added"), Count("removedAffinityCount", "Affinities removed"), Count("changedAffinityCount", "Affinities changed"),
                Count("catalogHeadRevision", "Catalogue head revision"), AuthorityCommandId],
            [Reason]);
        Add(AuditActions.UserPreferencesUpdated, "Personal preferences changed", "A member changed their regional preferences (modes only).",
            [Count("revision", "Preference revision"), Status("timeZone", "Time zone mode"), Status("dateFormat", "Date format mode"), Status("numberFormat", "Number format mode"), Status("language", "Language mode")]);

        // Security monitoring
        Add(AuditActions.SecurityIncidentDetected, "Security incident detected", "A verification problem was observed while serving a request.",
            [Code("incidentType", "Incident type"), Code("detectionSource", "Detection source"), Code("verificationErrorCode", "Verification error")], null, IncidentDetectedDescription());
        Add(AuditActions.SecurityIncidentViewed, "Security incident viewed", "A security incident was viewed.", []);
        Add(AuditActions.RecordOwnershipHistoryViewed, "Ownership history viewed", "A record's ownership history was viewed.", [Count("returnedCount", "Changes shown")]);
        Add(AuditActions.MemberOwnedRecordsViewed, "Member's owned records listed", "The records a member owns were listed for reassignment.",
            [Id("memberUserId", "Member"), Count("returnedCount", "Records listed")]);
        Add(AuditActions.SecurityIncidentStatusChanged, "Security incident status changed", "A security incident's status changed.",
            [Status("previousStatus", "Previous status"), Status("incidentStatus", "Status"), Status("explanationProvided", "Explanation provided")], null, IncidentStatusDescription());
        Add(AuditActions.SecurityIncidentAssigned, "Security incident assigned", "A security incident's investigator changed.", [Id("previousAssigneeUserId", "Previous investigator"), Id("assigneeUserId", "Investigator")]);
        Add(AuditActions.SecurityIncidentNoteAdded, "Investigation note added", "An investigation note was added; its text is not in the audit.", [Id("securityIncidentNoteId", "Note")], [FreeText("noteLength", "Note length")]);
        Add(AuditActions.DecryptionFailed, "Decryption failed", "A protected value or document could not be decrypted; nothing was released.",
            [Code("reasonCode", "Reason code"), Code("protectedItemKind", "Item kind"), Id("fieldValueItemId", "Field value item"), Count("versionNumber", "Version")], null, DecryptionDescription());

        // Audit access (this explorer)
        foreach (var (action, label, description) in new[]
                 {
                     (AuditActions.AuditEventsViewed, "Audit explorer page viewed", "A page of the audit explorer was served after the Authority authorized and recorded the access."),
                     (AuditActions.AuditEventViewed, "Audit event viewed", "An audit event's detail was served after the Authority authorized and recorded the access."),
                 })
        {
            Add(action, label, description, [Status("deliveryOutcome", "Delivery (business-reported)"), Count("authorityJournalRevision", "Authority audit-stream revision"), Code("accessKind", "Access kind"), Id("filterDigest", "Filter digest")]);
        }

        return entries.ToDictionary(e => e.Action, StringComparer.Ordinal);
    }

    [GeneratedRegex("^record status changed from [A-Za-z]{1,32} to [A-Za-z]{1,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex LifecycleDescription();

    [GeneratedRegex("^earlier version [0-9]{1,18} restored as a new revision$", RegexOptions.CultureInvariant)]
    private static partial Regex RestoreDescription();

    [GeneratedRegex("^security incident detected: [A-Za-z]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex IncidentDetectedDescription();

    [GeneratedRegex("^security incident status changed from [A-Za-z]{1,32} to [A-Za-z]{1,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex IncidentStatusDescription();

    [GeneratedRegex("^a protected (document|field value) could not be decrypted \\([A-Z_]{1,64}\\); nothing was released$", RegexOptions.CultureInvariant)]
    private static partial Regex DecryptionDescription();
}
