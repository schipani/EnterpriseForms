using System.Security.Cryptography;
using System.Text;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.RelatedForms;

namespace EnterpriseForms.Application.Features.Imports.Planning;

/// <summary>
/// One form of an import (the target, or a child form reachable through its active relationship definitions) at its current published
/// version: the layout, field definitions, options, groups and active child relationships, read from BusinessDb (untrusted), plus the
/// business-side layout digest (SHA-256 of the canonical layout, the C-188 <c>layout-digest/v1</c> the Authority registered). Every use
/// compares that digest with the Authority's <c>LayoutDigest</c> for the version (§3.5).
/// </summary>
public sealed record ImportCatalogForm(
    FormDefinition Definition,
    FormVersion Version,
    FormLayout Layout,
    IReadOnlyList<FieldDefinition> Fields,
    IReadOnlyList<FieldOption> Options,
    IReadOnlyList<GroupDefinition> Groups,
    IReadOnlyList<FormRelationshipDefinition> ChildRelationships,
    string LayoutDigestHex)
{
    public Guid FormDefinitionId => Definition.FormDefinitionId;

    public Guid FormVersionId => Version.FormVersionId;

    /// <summary>Field ids placed in the current version (fields and document collections).</summary>
    public IReadOnlySet<Guid> PlacedFieldIds { get; } = Layout.FieldElements.Where(e => e.FieldDefinitionId is not null).Select(e => e.FieldDefinitionId!.Value).ToHashSet();

    /// <summary>Repeating groups placed in the current version.</summary>
    public IReadOnlySet<Guid> PlacedGroupIds { get; } = Layout.Sections.Where(s => s.Repeat is not null).Select(s => s.Repeat!.GroupDefinitionId).ToHashSet();
}

public sealed class ImportCatalog
{
    private ImportCatalog(Guid targetFormDefinitionId, IReadOnlyDictionary<Guid, ImportCatalogForm> forms)
    {
        TargetFormDefinitionId = targetFormDefinitionId;
        Forms = forms;
    }

    public Guid TargetFormDefinitionId { get; }

    public IReadOnlyDictionary<Guid, ImportCatalogForm> Forms { get; }

    public ImportCatalogForm Target => Forms[TargetFormDefinitionId];

    /// <summary>
    /// Loads the target form and every child form reachable through active relationship definitions (at most <paramref name="maximumDepth"/>
    /// levels). A form without a published version (or not active) is refused for the target and skipped for children (their items become
    /// row errors when the source needs them).
    /// </summary>
    public static async Task<ImportCatalog> LoadAsync(IBusinessScope scope, Guid organizationId, Guid targetFormDefinitionId, int maximumDepth, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var forms = new Dictionary<Guid, ImportCatalogForm>();
        var pending = new Queue<(Guid FormId, int Depth)>();
        pending.Enqueue((targetFormDefinitionId, 1));
        while (pending.Count > 0)
        {
            var (formId, depth) = pending.Dequeue();
            if (forms.ContainsKey(formId))
            {
                continue;
            }

            var form = await LoadFormAsync(scope, organizationId, formId, formId == targetFormDefinitionId, cancellationToken).ConfigureAwait(false);
            if (form is null)
            {
                if (formId == targetFormDefinitionId)
                {
                    throw new BusinessException("FORM_NOT_PUBLISHED", 422, "the target form has no published version");
                }

                continue;
            }

            forms[formId] = form;
            if (depth < maximumDepth)
            {
                foreach (var relationship in form.ChildRelationships)
                {
                    pending.Enqueue((relationship.ChildFormDefinitionId, depth + 1));
                }
            }
        }

        return new ImportCatalog(targetFormDefinitionId, forms);
    }

    /// <summary>The business-side digest of a stored version's layout (canonicalized again, as publication does; jsonb re-spaces text).</summary>
    public static string LayoutDigestHex(string storedLayoutJson) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormLayoutCodec.Serialize(FormLayoutCodec.Parse(storedLayoutJson)))));

    private static async Task<ImportCatalogForm?> LoadFormAsync(IBusinessScope scope, Guid organizationId, Guid formId, bool target, CancellationToken cancellationToken)
    {
        var definition = await scope.FindFormDefinitionAsync(organizationId, formId, cancellationToken).ConfigureAwait(false);
        if (target && definition is not null && definition.TenantId == organizationId)
        {
            // Phase C16 (OD-AI-7): an archived target form takes no imported records (an archived child form simply leaves the catalog).
            FormArchival.ThrowIfArchived(definition);
        }

        if (definition is null || definition.TenantId != organizationId || definition.CurrentFormVersionId is null || definition.LifecycleStatus != "Active")
        {
            return null;
        }

        var version = await scope.FindFormVersionAsync(definition.CurrentFormVersionId.Value, cancellationToken).ConfigureAwait(false);
        if (version is null || version.FormDefinitionId != formId)
        {
            return null;
        }

        var fields = await scope.GetFieldDefinitionsAsync(formId, cancellationToken).ConfigureAwait(false);
        var options = await scope.GetFieldOptionsAsync(formId, cancellationToken).ConfigureAwait(false);
        var groups = await scope.GetGroupDefinitionsAsync(formId, cancellationToken).ConfigureAwait(false);
        var relationships = (await scope.GetRelationshipDefinitionsAsync(organizationId, formId, cancellationToken).ConfigureAwait(false))
            .Where(r => r.LifecycleStatus == "Active" && r.ParentFormDefinitionId == formId && r.TenantId == organizationId).ToList();
        return new ImportCatalogForm(definition, version, FormLayoutCodec.Parse(version.LayoutJson), fields, options, groups, relationships, LayoutDigestHex(version.LayoutJson));
    }
}
