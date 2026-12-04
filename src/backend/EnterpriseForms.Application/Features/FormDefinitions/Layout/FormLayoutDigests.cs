using System.Security.Cryptography;
using System.Text;

namespace EnterpriseForms.Application.Features.FormDefinitions.Layout;

/// <summary>
/// The canonical layout digest (C-188): SHA-256, lower-case hex, of the canonical serialization of a parsed layout, the digest the Authority
/// registers for a published version. Phase C17 (review C17-m6): the export binds every definition version of a governance package to it and
/// the migration import recomputes it from the version entry; a layout that does not parse has no digest (null) and is refused.
/// </summary>
public static class FormLayoutDigests
{
    public static string? CanonicalDigestHex(string layoutJson)
    {
        try
        {
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormLayoutCodec.Serialize(FormLayoutCodec.Parse(layoutJson)))));
        }
        catch (Exception ex) when (ex is Common.BusinessException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
