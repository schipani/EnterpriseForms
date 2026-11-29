using System.Buffers;
using System.Text;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Sources;

/// <summary>
/// Phase C13 WP2 (WP-0 §3.1): the format of a source is identified from its content, never from a file name or a declared type. A ZIP local
/// header signature is the <c>JsonArchive</c>; a first non-whitespace byte <c>{</c> (after an optional UTF-8 BOM) is JSON; other valid UTF-8
/// text is CSV. Anything else (binary, invalid UTF-8, NUL bytes) is refused with <see cref="ImportSourceErrorCodes.FormatUnsupported"/>.
/// The head may end inside a multi-byte sequence (it is a prefix of the source); that incomplete tail is not a refusal.
/// </summary>
public static class ImportSourceSniffer
{
    private static ReadOnlySpan<byte> ZipLocalHeader => [0x50, 0x4B, 0x03, 0x04];

    private static ReadOnlySpan<byte> ByteOrderMark => [0xEF, 0xBB, 0xBF];

    public static string Detect(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith(ZipLocalHeader))
        {
            return ImportSourceFormats.JsonArchive;
        }

        var text = head.StartsWith(ByteOrderMark) ? head[ByteOrderMark.Length..] : head;
        if (!IsUtf8Prefix(text))
        {
            throw new ImportSourceException(ImportSourceErrorCodes.FormatUnsupported, "the source is neither UTF-8 text nor a stored ZIP archive");
        }

        foreach (var b in text)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                continue;
            }

            return b == (byte)'{' ? ImportSourceFormats.Json : ImportSourceFormats.Csv;
        }

        return ImportSourceFormats.Csv;
    }

    /// <summary>True when <paramref name="data"/> is valid UTF-8 without NUL, allowing an incomplete final sequence.</summary>
    private static bool IsUtf8Prefix(ReadOnlySpan<byte> data)
    {
        if (data.Contains((byte)0))
        {
            return false;
        }

        while (!data.IsEmpty)
        {
            var status = Rune.DecodeFromUtf8(data, out _, out var consumed);
            if (status == OperationStatus.NeedMoreData)
            {
                return true;
            }

            if (status != OperationStatus.Done)
            {
                return false;
            }

            data = data[consumed..];
        }

        return true;
    }
}
