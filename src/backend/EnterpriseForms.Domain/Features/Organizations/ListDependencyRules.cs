namespace EnterpriseForms.Domain.Features.Organizations;

/// <summary>A list as the dependency rules see it: its scope owner (null tenant for a global list).</summary>
public readonly record struct DependencyListScope(Guid OptionListId, Guid? TenantId);

/// <summary>One dependency edge as the rules see it.</summary>
public readonly record struct DependencyEdge(Guid ParentOptionListItemId, Guid ChildOptionListItemId, Guid? TenantId);

/// <summary>
/// Pure §4F/§3.3 rules for <see cref="ListOptionDependency"/>: parent and child are different items of different lists; a global edge links
/// two global lists; an organization edge links lists that are global or the organization's own (never another organization's); and the
/// list graph formed by every effective edge (global plus the organization's) is acyclic. The database guard repeats the scope rule; the
/// cycle rule is enforced here (and by the Authority-anchored command), because a cycle spans rows.
/// </summary>
public static class ListDependencyRules
{
    /// <summary>
    /// Validates <paramref name="edges"/> (the complete effective edge set after the change: global edges plus one organization's edges).
    /// Returns the scope violations of the individual edges first, then one <see cref="CatalogRuleCodes.DependencyCycle"/> per cyclic list.
    /// </summary>
    /// <param name="edges">Every effective edge after the change.</param>
    /// <param name="itemLists">Item id → the list that holds it.</param>
    /// <param name="lists">List id → its scope.</param>
    public static IReadOnlyList<CatalogRuleViolation> Validate(
        IReadOnlyCollection<DependencyEdge> edges,
        IReadOnlyDictionary<Guid, Guid> itemLists,
        IReadOnlyDictionary<Guid, DependencyListScope> lists)
    {
        ArgumentNullException.ThrowIfNull(edges);
        ArgumentNullException.ThrowIfNull(itemLists);
        ArgumentNullException.ThrowIfNull(lists);
        var violations = new List<CatalogRuleViolation>();
        var graph = new Dictionary<Guid, SortedSet<Guid>>();
        foreach (var edge in edges)
        {
            if (!IsEdgeInScope(edge, itemLists, lists, out var parentList, out var childList))
            {
                violations.Add(new CatalogRuleViolation(CatalogRuleCodes.DependencyScopeInvalid, CatalogTypeKeys.ListOption, edge.ChildOptionListItemId));
                continue;
            }

            if (!graph.TryGetValue(parentList, out var children))
            {
                graph[parentList] = children = [];
            }

            children.Add(childList);
        }

        foreach (var list in FindCyclicLists(graph))
        {
            violations.Add(new CatalogRuleViolation(CatalogRuleCodes.DependencyCycle, CatalogTypeKeys.ListOption, list));
        }

        return violations;
    }

    /// <summary>The per-edge scope rule (self reference, same list, unknown item, cross-tenant or global-to-tenant edge).</summary>
    public static bool IsEdgeInScope(DependencyEdge edge, IReadOnlyDictionary<Guid, Guid> itemLists, IReadOnlyDictionary<Guid, DependencyListScope> lists, out Guid parentList, out Guid childList)
    {
        ArgumentNullException.ThrowIfNull(itemLists);
        ArgumentNullException.ThrowIfNull(lists);
        parentList = childList = Guid.Empty;
        if (edge.ParentOptionListItemId == edge.ChildOptionListItemId
            || !itemLists.TryGetValue(edge.ParentOptionListItemId, out parentList) || !itemLists.TryGetValue(edge.ChildOptionListItemId, out childList)
            || parentList == childList
            || !lists.TryGetValue(parentList, out var parentScope) || !lists.TryGetValue(childList, out var childScope))
        {
            return false;
        }

        return edge.TenantId is { } tenant
            ? (parentScope.TenantId is null || parentScope.TenantId == tenant) && (childScope.TenantId is null || childScope.TenantId == tenant)
            : parentScope.TenantId is null && childScope.TenantId is null;
    }

    /// <summary>Lists that lie on a cycle of the list graph (deterministic order).</summary>
    public static IReadOnlyList<Guid> FindCyclicLists(IReadOnlyDictionary<Guid, SortedSet<Guid>> graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var cyclic = new SortedSet<Guid>();
        foreach (var start in graph.Keys.Order())
        {
            // A list is cyclic when it is reachable from one of its own children.
            var seen = new HashSet<Guid>();
            var stack = new Stack<Guid>(graph[start]);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (node == start)
                {
                    cyclic.Add(start);
                    break;
                }

                if (seen.Add(node) && graph.TryGetValue(node, out var next))
                {
                    foreach (var child in next)
                    {
                        stack.Push(child);
                    }
                }
            }
        }

        return [.. cyclic];
    }
}
