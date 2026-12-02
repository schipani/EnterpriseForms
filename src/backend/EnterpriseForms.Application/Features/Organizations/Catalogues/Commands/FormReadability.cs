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

    /// <summary>The access of each form (bounded by the caller's list; one Authority call per form).</summary>
    public async Task<Dictionary<Guid, FormReadAccess>> GetManyAsync(RequestContext context, IEnumerable<Guid> formDefinitionIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, FormReadAccess>();
        foreach (var id in formDefinitionIds.Distinct())
        {
            result[id] = await GetAsync(context, id, cancellationToken).ConfigureAwait(false);
        }

        return result;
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
    public static HashSet<Guid> PublishedOptionIds(PublishedOptionForm? form)
    {
        if (form is null)
        {
            return [];
        }

        try
        {
            return [.. FormLayoutCodec.Parse(form.LayoutJson).Sections.SelectMany(s => s.Elements).SelectMany(e => e.Options ?? []).Select(o => o.FieldOptionId)];
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or BusinessException or ArgumentException or InvalidOperationException)
        {
            return [];
        }
    }
}
