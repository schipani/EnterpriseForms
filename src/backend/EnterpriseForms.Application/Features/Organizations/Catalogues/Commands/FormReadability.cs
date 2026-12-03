using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;

/// <summary>How the caller may read a form for the FIELD_OPTION overlay (OD-C14b-9 C, delta review M1, M2).</summary>
public enum FormReadAccess
{
    /// <summary>No DIRECT design or create_record grant (team-derived grants do not count), or the form does not exist: indistinguishable.</summary>
    None,

    /// <summary>A direct create_record grant only: the current published version's options only.</summary>
    CreateRecordOnly,

    /// <summary>A direct design grant: every option of the form, drafts included.</summary>
    Design,
}

/// <summary>
/// Phase C14b (OD-C14b-9 C): the business-side view of the FIELD_OPTION read condition, used to LIST and pre-check. It reads the Authority's
/// own form access state (direct user subjects of <c>designer</c> and <c>form_user</c>; available to an organization owner) — never business
/// grant rows. The Authority repeats the decision itself at prepare and commit, so this view only narrows what is shown; a team-derived
/// grant never qualifies. A form the caller cannot read is treated exactly like a nonexistent one.
/// </summary>
public sealed class FormReadability(IAuthorizationAuthorityClient authority)
{
    public async Task<FormReadAccess> GetAsync(RequestContext context, Guid formDefinitionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        FormAccessState state;
        try
        {
            state = await authority.GetFormAccessAsync(context.ToDelegatedUser(), context.OrganizationId, formDefinitionId, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.HttpStatusCode is 403 or 404)
        {
            return FormReadAccess.None;
        }

        bool Direct(IReadOnlyList<FormAccessSubjectState> subjects) => subjects.Any(s => s.SubjectKind == "User" && s.SubjectId == context.LocalUserId);
        return Direct(state.Designers) ? FormReadAccess.Design : Direct(state.FormUsers) ? FormReadAccess.CreateRecordOnly : FormReadAccess.None;
    }

    /// <summary>
    /// The access of each form, in ONE batch per request (review M-4): the Authority offers no batched form-access read, so the per-form reads
    /// run concurrently (at most <see cref="MaximumConcurrentReads"/> at a time) and a handler asks once for the union of the forms it needs
    /// (stated residual: one Authority round trip per form, in parallel). Duplicates are read once.
    /// </summary>
    public async Task<Dictionary<Guid, FormReadAccess>> GetManyAsync(RequestContext context, IEnumerable<Guid> formDefinitionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(formDefinitionIds);
        var ids = formDefinitionIds.Distinct().ToList();
        var result = new System.Collections.Concurrent.ConcurrentDictionary<Guid, FormReadAccess>();
        await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = MaximumConcurrentReads, CancellationToken = cancellationToken }, async (id, token) =>
            result[id] = await GetAsync(context, id, token).ConfigureAwait(false)).ConfigureAwait(false);
        return new Dictionary<Guid, FormReadAccess>(result);
    }

    /// <summary>The bound on concurrent Authority form-access reads of one request.</summary>
    public const int MaximumConcurrentReads = 8;

    /// <summary>
    /// Security review m-3 (OD-C14b-9 (a), same timing class): when a request names a form or option that does not exist, one Authority read
    /// is still made (for a random id, answered like an unreadable form), so a nonexistent id and an existing unreadable one cost the same.
    /// </summary>
    public Task EqualizeTimingAsync(RequestContext context, CancellationToken cancellationToken) => GetAsync(context, Guid.CreateVersion7(), cancellationToken);

    /// <summary>
    /// Security review m-1: option id → the label of the CURRENT PUBLISHED version's option snapshot (what a create_record-only caller may see;
    /// a designer's unpublished rename is never shown). Empty when the layout cannot be read.
    /// </summary>
    public static Dictionary<Guid, string> PublishedOptionLabels(PublishedOptionForm? form)
    {
        if (form is null)
        {
            return [];
        }

        try
        {
            return FormLayoutCodec.Parse(form.LayoutJson).Sections.SelectMany(s => s.Elements).SelectMany(e => e.Options ?? []).GroupBy(o => o.FieldOptionId).ToDictionary(g => g.Key, g => g.First().Label);
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or BusinessException or ArgumentException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>
    /// Security review M-1 (invariant 5, §3.8): the live options of the forms the caller may read — every live option with <c>design</c>,
    /// only the current published version's options with <c>create_record</c> only, nothing of a form the caller cannot read. Impact counts
    /// (form bindings, bound fields) are computed only over these.
    /// </summary>
    public static IEnumerable<CatalogFieldOptionFact> ReadableOptions(IEnumerable<PublishedOptionForm> forms, IReadOnlyDictionary<Guid, FormReadAccess> access)
    {
        ArgumentNullException.ThrowIfNull(forms);
        ArgumentNullException.ThrowIfNull(access);
        foreach (var form in forms)
        {
            switch (access.GetValueOrDefault(form.FormDefinitionId))
            {
                case FormReadAccess.Design:
                    foreach (var option in form.LiveOptions)
                    {
                        yield return option;
                    }

                    break;
                case FormReadAccess.CreateRecordOnly:
                    var published = PublishedOptionIds(form);
                    foreach (var option in form.LiveOptions.Where(o => published.Contains(o.FieldOptionId)))
                    {
                        yield return option;
                    }

                    break;
            }
        }
    }

    /// <summary>Field id → the current published version's source-language label (empty when the layout cannot be read).</summary>
    public static Dictionary<Guid, string> PublishedFieldLabels(PublishedOptionForm? form)
    {
        if (form is null)
        {
            return [];
        }

        try
        {
            return FormLayoutCodec.Parse(form.LayoutJson).Sections.SelectMany(s => s.Elements).Where(e => e.FieldDefinitionId is not null)
                .GroupBy(e => e.FieldDefinitionId!.Value).ToDictionary(g => g.Key, g => g.First().Label);
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or BusinessException or ArgumentException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>The option ids of a form's current published version snapshot (what a create_record-only caller may see and restrict).</summary>
    public static HashSet<Guid> PublishedOptionIds(PublishedOptionForm? form) => form is null ? [] : LayoutOptionIds(form.LayoutJson);

    /// <summary>
    /// Stage B fix (scenario 5, review M-3): the options the caller may restrict — with a DIRECT design grant, the options of every published
    /// version up to the current one (<paramref name="publishedLayouts"/>; a field the current version no longer places keeps its options
    /// restrictable, as the Authority admits for a designer); with create_record only, the current published version's options (m-1).
    /// </summary>
    public static HashSet<Guid> RestrictableOptionIds(PublishedOptionForm? form, FormReadAccess access, IReadOnlyList<string>? publishedLayouts)
    {
        if (form is null || access == FormReadAccess.None)
        {
            return [];
        }

        var ids = PublishedOptionIds(form);
        if (access == FormReadAccess.Design)
        {
            foreach (var layout in publishedLayouts ?? [])
            {
                ids.UnionWith(LayoutOptionIds(layout));
            }
        }

        return ids;
    }

    private static HashSet<Guid> LayoutOptionIds(string layoutJson)
    {
        try
        {
            return [.. FormLayoutCodec.Parse(layoutJson).Sections.SelectMany(s => s.Elements).SelectMany(e => e.Options ?? []).Select(o => o.FieldOptionId)];
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or BusinessException or ArgumentException or InvalidOperationException)
        {
            return [];
        }
    }
}
