using EnterpriseForms.Application.Common;

namespace EnterpriseForms.Application.Features.FormDefinitions.Layout;

/// <summary>
/// Phase C16 nested repeating groups: a group may repeat inside the entries of another group of the same form, at most
/// <see cref="MaxDepth"/> levels deep (a record-level group is level 1). The parent link is permanent on the group definition;
/// a layout mirrors it on the section (<c>repeat.parentGroupDefinitionId</c>) so the renderer can nest without the catalogue.
/// </summary>
public static class GroupNesting
{
    public const int MaxDepth = 3;

    /// <summary>
    /// Depth of <paramref name="groupDefinitionId"/> (1 = record level) under <paramref name="parentOf"/>. Throws 422
    /// <c>GROUP_NESTING_CYCLE</c> when the chain loops or names an unknown group, and <c>GROUP_NESTING_TOO_DEEP</c> past the limit.
    /// </summary>
    public static int Depth(Guid groupDefinitionId, IReadOnlyDictionary<Guid, Guid?> parentOf)
    {
        ArgumentNullException.ThrowIfNull(parentOf);
        var seen = new HashSet<Guid> { groupDefinitionId };
        var depth = 1;
        var current = groupDefinitionId;
        while (parentOf.TryGetValue(current, out var parent) && parent is { } next)
        {
            if (!seen.Add(next) || !parentOf.ContainsKey(next))
            {
                throw new BusinessException("LAYOUT_INVALID", 422, "repeating sections cannot repeat inside themselves") { Reason = ErrorReason.Of("GROUP_NESTING_CYCLE") };
            }

            depth++;
            if (depth > MaxDepth)
            {
                throw TooDeep();
            }

            current = next;
        }

        return depth;
    }

    public static BusinessException TooDeep() =>
        new("LAYOUT_INVALID", 422, $"repeating sections can be nested at most {MaxDepth} levels deep") { Reason = ErrorReason.Of("GROUP_NESTING_TOO_DEEP").Number("maxDepth", MaxDepth) };
}
