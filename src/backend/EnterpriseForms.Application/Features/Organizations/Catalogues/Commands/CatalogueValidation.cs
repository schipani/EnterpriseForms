using System.Text;
using EnterpriseForms.Application.Common;

using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;

/// <summary>Shared business-side validations of the catalogue commands (the Authority repeats the invariants it can check from bodies).</summary>
public static class CatalogueValidation
{
    public const int MaximumReasonLength = 500;
    public const int MaximumChangesPerCommand = 2000;

    /// <summary>The owner's reason: plain text, NFC, no markup or control characters, at most 500 characters (Internal classification).</summary>
    public static string? Reason(string? text, bool required)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return required
                ? throw new BusinessException("INVALID_REQUEST", 422, "a reason is required") { Reason = ErrorReason.Of("CATALOG_REASON_INVALID").Number("maxLength", MaximumReasonLength) }
                : null;
        }

        if (trimmed.Length > MaximumReasonLength || !trimmed.IsNormalized(NormalizationForm.FormC) || trimmed.Any(c => c is '<' or '>' || (char.IsControl(c) && c is not '\n')))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "the reason must be plain text of at most 500 characters") { Reason = ErrorReason.Of("CATALOG_REASON_INVALID").Number("maxLength", MaximumReasonLength) };
        }

        return trimmed;
    }

    /// <summary>Maps the first WP-A2 rule violation to its refusal (code-keyed; names only the catalogue type).</summary>
    public static BusinessException FromViolation(CatalogRuleViolation violation)
    {
        ArgumentNullException.ThrowIfNull(violation);
        var status = OrganizationCatalogErrorCodes.HttpStatusByCode.GetValueOrDefault(violation.Code, 422);
        return violation.Code switch
        {
            CatalogRuleCodes.CatalogWouldBeEmpty => new BusinessException(OrganizationCatalogErrorCodes.CatalogWouldBeEmpty, status, "a mandatory catalogue would have no enabled entry"),
            CatalogRuleCodes.OrganizationDefaultDisabled => new BusinessException(OrganizationCatalogErrorCodes.OrganizationDefaultDisabled, status, "an organization default would be disabled without a replacement"),
            CatalogRuleCodes.FallbackLanguageRequired => new BusinessException(OrganizationCatalogErrorCodes.FallbackLanguageRequired, status, "English is the translation fallback and stays enabled"),
            CatalogRuleCodes.DefaultRegionMismatch => new BusinessException(OrganizationCatalogErrorCodes.DefaultRegionMismatch, status, "the default region does not contain the default country"),
            CatalogRuleCodes.DependencyCycle => new BusinessException(OrganizationCatalogErrorCodes.DependencyCycle, status, "the dependencies would form a cycle"),
            CatalogRuleCodes.DependencyScopeInvalid => new BusinessException(OrganizationCatalogErrorCodes.DependencyScopeInvalid, status, "a dependency links items outside its scope"),
            _ => new BusinessException(OrganizationCatalogErrorCodes.PolicyReferenceInvalid, 422, "a policy reference does not match its catalogue type"),
        };
    }

    /// <summary>
    /// M10 (WP-0 §3.2): a FIELD_OPTION or LIST_OPTION batch must not leave a statically required option field of any form's CURRENT published
    /// version with no available option (when it had one before). The refusal names the field only for a form the caller may read
    /// (direct design or create_record grant); otherwise only "a form you cannot read" — no ids, counts or labels (accepted minimal disclosure).
    /// Published versions are unverified business rows until G21-TA (availability-only residual, re-review m-4).
    /// </summary>
    public static async Task RequireRequiredFieldsKeepAnOptionAsync(
        RequestContext context,
        OrganizationCatalogState state,
        IReadOnlySet<Guid> candidateDisabledFieldOptions,
        IReadOnlySet<Guid> candidateDisabledListItems,
        IReadOnlyList<PublishedOptionForm> forms,
        FormReadability readability,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(forms);
        ArgumentNullException.ThrowIfNull(readability);
        bool ListItemOk(Guid? item, IReadOnlySet<Guid> disabled) =>
            item is not { } id || (!disabled.Contains(id) && state.FindListItem(id) is { } found && (found.OptionListId is var list && (state.FindList(list)?.TenantId is not null || found.IsActive)));

        foreach (var form in forms.OrderBy(f => f.FormDefinitionId))
        {
            FormLayout layout;
            try
            {
                layout = FormLayoutCodec.Parse(form.LayoutJson);
            }
            catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or BusinessException or ArgumentException or InvalidOperationException)
            {
                continue;
            }

            var live = form.LiveOptions.ToDictionary(o => o.FieldOptionId);
            foreach (var element in layout.Sections.SelectMany(s => s.Elements).Where(e => e.Kind == "field" && e.Options is { Count: > 0 } && e.Validation.Required && e.FieldDefinitionId is not null))
            {
                int Count(IReadOnlySet<Guid> fieldDisabled, IReadOnlySet<Guid> listDisabled) => element.Options!.Count(o =>
                    o.IsActive && !fieldDisabled.Contains(o.FieldOptionId) && ListItemOk(live.GetValueOrDefault(o.FieldOptionId)?.OptionListItemId, listDisabled));
                var before = Count(state.DisabledEntries(CatalogTypeKeys.FieldOption), state.DisabledEntries(CatalogTypeKeys.ListOption));
                var after = Count(candidateDisabledFieldOptions, candidateDisabledListItems);
                if (before > 0 && after == 0)
                {
                    var access = await readability.GetAsync(context, form.FormDefinitionId, cancellationToken).ConfigureAwait(false);
                    throw new BusinessException(OrganizationCatalogErrorCodes.RequiredFieldWouldHaveNoOption, 422, "a required field would be left without any available option")
                    {
                        Reason = access == FormReadAccess.None
                            ? ErrorReason.Of("FORM_NOT_READABLE")
                            : ErrorReason.Of("REQUIRED_FIELD_NAMED").Identifier("formDefinitionId", form.FormDefinitionId).Key("fieldKey", form.FieldKeys.GetValueOrDefault(element.FieldDefinitionId!.Value)),
                    };
                }
            }
        }
    }
}
