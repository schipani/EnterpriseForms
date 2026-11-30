using System.Globalization;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Reports;

/// <summary>One row issue as stored on <c>import_job_rows.row_issue_codes_json</c> and written to reports (codes, target field keys, column indexes).</summary>
/// <param name="RejectedAttachmentOrdinals">Documents whose version was rejected by scanning (malware, type): never visible, chain stopped.</param>
/// <param name="StoppedAttachmentOrdinals">Documents whose chain stopped because the existing upload path refused a version (AI review M6).</param>
/// <param name="DocumentsSettled">
/// A scheduling hint: every document of the item was committed or stopped when the evidence total was <see cref="ImportJobRow.CommittedDocumentVersionCount"/>
/// (a step skips the item while the Authority evidence still shows that total; outcomes always come from the evidence).
/// </param>
public sealed record ImportRowIssues(IReadOnlyList<string> Codes, IReadOnlyList<string> FieldKeys, IReadOnlyList<int> ColumnIndexes, IReadOnlyList<int>? RejectedAttachmentOrdinals = null,
    IReadOnlyList<int>? StoppedAttachmentOrdinals = null, bool DocumentsSettled = false)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static ImportRowIssues From(IEnumerable<ImportIssue> issues)
    {
        var list = issues.ToList();
        return new ImportRowIssues(list.Select(i => i.Code).Distinct(StringComparer.Ordinal).ToList(), list.Where(i => i.FieldKey is not null).Select(i => i.FieldKey!).Distinct(StringComparer.Ordinal).ToList(),
            list.Where(i => i.ColumnIndex is not null).Select(i => i.ColumnIndex!.Value).Distinct().Order().ToList());
    }

    public static ImportRowIssues Parse(string? json) =>
        string.IsNullOrEmpty(json) ? new ImportRowIssues([], [], []) : JsonSerializer.Deserialize<ImportRowIssues>(json, Options) ?? new ImportRowIssues([], [], []);

    public string? Serialize() => Codes.Count == 0 && FieldKeys.Count == 0 && ColumnIndexes.Count == 0 && (RejectedAttachmentOrdinals?.Count ?? 0) == 0 && (StoppedAttachmentOrdinals?.Count ?? 0) == 0 && !DocumentsSettled
        ? null
        : JsonSerializer.Serialize(this, Options);
}

/// <summary>
/// Phase C13 WP2/WP3 (WP-0 §3.11 "Reports", §3.12): the dry-run and execution reports as CSV. They carry codes, row numbers, item paths,
/// target field keys and source columns by index only — never a source value, header or file name — and every cell is neutralized with the
/// C12 <see cref="ExportCsv"/> rules (formula prefixes, quoting). The execution report's outcomes come from Authority evidence; data errors
/// are labelled as business-derived. An execution report written when the job ended without the Authority's evidence (WP-0 §3.14) labels
/// those outcomes <c>ProvisionalNoAuthorityEvidence</c>; the sweeper replaces it with an evidence-derived report once it reads the evidence.
/// </summary>
public static class ImportReportWriter
{
    /// <summary>The <c>outcome_source</c> of an outcome that comes from Authority evidence.</summary>
    public const string AuthorityEvidenceSource = "AuthorityEvidence";

    /// <summary>The <c>outcome_source</c> of such an outcome while the evidence could not be read (the job ended during an Authority outage).</summary>
    public const string ProvisionalSource = "ProvisionalNoAuthorityEvidence";

    private static readonly string[] Header = ["row_number", "item_path", "parent_item_path", "outcome", "outcome_source", "issue_codes", "target_field_keys", "source_column_indexes", "form_record_id", "committed_document_versions"];

    public static byte[] Write(IEnumerable<ImportJobRow> rows, bool provisional = false)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var builder = new StringBuilder();
        builder.Append(ExportCsv.Row(Header.Select(ExportCsv.StringCell)));
        foreach (var row in rows.OrderBy(r => r.ItemOrdinal))
        {
            var issues = ImportRowIssues.Parse(row.RowIssueCodesJson);
            var source = row.RowOutcomeCode is ImportRowOutcomes.Committed or ImportRowOutcomes.RegisteredNotCommitted or ImportRowOutcomes.NotStarted or ImportRowOutcomes.ChangedOutsideImport
                ? (provisional ? ProvisionalSource : AuthorityEvidenceSource) : "BusinessValidation";
            builder.Append(ExportCsv.Row(new[]
            {
                row.RowNumber.ToString(CultureInfo.InvariantCulture), row.ItemPath, row.ParentItemPath ?? string.Empty, row.RowOutcomeCode, source,
                string.Join(' ', issues.Codes), string.Join(' ', issues.FieldKeys), string.Join(' ', issues.ColumnIndexes.Select(i => i.ToString(CultureInfo.InvariantCulture))),
                row.RowOutcomeCode == ImportRowOutcomes.Committed ? row.CreatedFormRecordId?.ToString("D") ?? string.Empty : string.Empty,
                row.CommittedDocumentVersionCount.ToString(CultureInfo.InvariantCulture),
            }.Select(ExportCsv.StringCell)));
        }

        var body = Encoding.UTF8.GetBytes(builder.ToString());
        return [.. ExportCsv.ByteOrderMark, .. body];
    }
}
