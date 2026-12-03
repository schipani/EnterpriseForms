using EnterpriseForms.Application.Features.FormDefinitions.Layout;

namespace EnterpriseForms.Application.Features.FormRecords.Ports;

/// <summary>
/// Phase C12 (WP-0 §1 table, DR-21; ADR-ARCH-001): the FormRecords feature's public port for the authorized projected layout, so another
/// feature (Exports) projects a layout exactly as the record read does without reaching into <c>GetFormRecordHandler</c>. Only the
/// sections and elements of authorized fields and document collections remain; repeating sections are removed (a partial projection never
/// carries occurrence structure) and rule, filter and column-start metadata is dropped so no hidden field is referenced.
/// </summary>
public static class AuthorizedRecordLayout
{
    public static FormLayout Project(FormLayout layout, IReadOnlySet<Guid> authorizedFieldIds, IReadOnlySet<Guid> authorizedDocumentFieldIds) =>
        Filter(layout, authorizedFieldIds, authorizedDocumentFieldIds, keepRepeatingSections: false);

    /// <summary>
    /// C12 review finding 7: a complete projection narrowed to a field selection. As <see cref="Project"/>, but repeating sections are kept
    /// (a full reader's export carries their occurrences) with only their selected elements; nothing unselected stays referenced.
    /// </summary>
    public static FormLayout ProjectToSelection(FormLayout layout, IReadOnlySet<Guid> selectedFieldIds, IReadOnlySet<Guid> selectedDocumentFieldIds) =>
        Filter(layout, selectedFieldIds, selectedDocumentFieldIds, keepRepeatingSections: true);

    private static FormLayout Filter(FormLayout layout, IReadOnlySet<Guid> authorizedFieldIds, IReadOnlySet<Guid> authorizedDocumentFieldIds, bool keepRepeatingSections)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(authorizedFieldIds);
        ArgumentNullException.ThrowIfNull(authorizedDocumentFieldIds);
        var sections = layout.Sections
            .Where(section => keepRepeatingSections || section.Repeat is null)
            .Select(section => section with
            {
                Elements = section.Elements.Where(e => e.Kind switch
                {
                    LayoutElementKinds.Field => e.FieldDefinitionId is { } id && authorizedFieldIds.Contains(id),
                    LayoutElementKinds.DocumentCollection => e.FieldDefinitionId is { } id && authorizedDocumentFieldIds.Contains(id),
                    _ => false,
                }).Select(e => e with { VisibleWhen = null, RequiredWhen = null, ClearWhenHidden = false, OptionFilter = null, OptionDependency = null, Layout = e.Layout with { ColumnStart = null } }).ToList(),
            })
            .Where(section => section.Elements.Count > 0)
            .ToList();
        return layout with { Sections = sections };
    }
}
