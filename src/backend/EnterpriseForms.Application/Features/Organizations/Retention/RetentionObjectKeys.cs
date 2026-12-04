namespace EnterpriseForms.Application.Features.Organizations.Retention;

/// <summary>
/// C16-AIR-R01 (defence in depth): the key space a retention disposition may delete in. Document objects are written only as
/// <c>documents/{organization:N}/{record:N}/{attachment:N}/v{version}-...</c> (upload processing and document restore); a key outside the
/// record's (or the version's) prefix is never deleted, even when the Authority verified the row that names it.
/// </summary>
public static class RetentionObjectKeys
{
    public static bool IsRecordKey(string key, Guid organizationId, Guid formRecordId) =>
        key is not null && key.StartsWith($"documents/{organizationId:N}/{formRecordId:N}/", StringComparison.Ordinal) && !key.Contains("..", StringComparison.Ordinal);

    public static bool IsVersionKey(string key, Guid organizationId, Guid formRecordId, Guid fileAttachmentId, int versionNumber) =>
        IsRecordKey(key, organizationId, formRecordId) && key.StartsWith($"documents/{organizationId:N}/{formRecordId:N}/{fileAttachmentId:N}/v{versionNumber}-", StringComparison.Ordinal);
}
