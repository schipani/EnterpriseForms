using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Common.Authority;

/// <summary>
/// Phase C16 (OD-AI-7): the single business refusal of new records for an archived form (create, child create, import, record wizard):
/// <c>409 FORM_ARCHIVED</c>. The business row is a fast hint; the Authority's registry state decides (its <c>FORM_ARCHIVED</c> denial or
/// command rejection passes through unchanged).
/// </summary>
public static class FormArchival
{
    public const string Code = "FORM_ARCHIVED";

    public static BusinessException Exception() => new(Code, 409, "the form is archived; it takes no new records until it is unarchived");

    public static void ThrowIfArchived(FormDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.LifecycleStatus == FormLifecycleStatuses.Archived)
        {
            throw Exception();
        }
    }

    /// <summary>Throws when the Authority denied <c>create_record</c> only because the form is archived.</summary>
    public static void ThrowIfArchived(PermissionDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision is { Allowed: false } && string.Equals(decision.DenialReasonCode, Code, StringComparison.Ordinal))
        {
            throw Exception();
        }
    }
}
