using System.Security.Cryptography;

namespace EnterpriseForms.Application.Features.Imports.Sources;

/// <summary>
/// Phase C13 (WP-0 §3.8 step 1, §3.10; AI review M4, M5): bounded-memory handling of one archive document entry. The entry is read in windows of
/// one upload chunk; at most one window is held at a time and nothing is buffered whole.
/// <list type="bullet">
/// <item><see cref="MatchesAsync"/> streams the entry and compares its SHA-256 with the signed manifest's (the dry run's refusal before any row,
/// and the execution's check before any chunk reaches the document pipeline);</item>
/// <item><see cref="SendAsync"/> reads the entry again, window by window, hands every window that the upload session has not received to the
/// pipeline, and returns the SHA-256 of all windows, which the caller compares once more before completing the upload (the bytes sent are the
/// bytes verified).</item>
/// </list>
/// </summary>
public static class ImportDocumentTransfer
{
    public static async Task<bool> MatchesAsync(IImportSourceBytes source, long offset, long length, string sha256Hex, int windowBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(windowBytes, 1);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (long position = 0; position < length; position += windowBytes)
        {
            var window = await ReadAsync(source, offset + position, Math.Min(windowBytes, length - position), cancellationToken).ConfigureAwait(false);
            try
            {
                hash.AppendData(window);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(window);
            }
        }

        return string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), sha256Hex, StringComparison.Ordinal);
    }

    /// <param name="received">Window indexes the upload session already holds (resumption: they are hashed, not sent again).</param>
    /// <param name="send">Sends one window: its index, its bytes (valid only during the call) and their length.</param>
    /// <param name="beforeWindow">Called before each window (the step lease heartbeat).</param>
    public static async Task<string> SendAsync(IImportSourceBytes source, long offset, long length, int windowBytes, IReadOnlySet<int> received, Func<int, ReadOnlyMemory<byte>, Task> send,
        Func<Task>? beforeWindow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(received);
        ArgumentNullException.ThrowIfNull(send);
        ArgumentOutOfRangeException.ThrowIfLessThan(windowBytes, 1);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var index = 0;
        for (long position = 0; position < length; position += windowBytes, index++)
        {
            if (beforeWindow is not null)
            {
                await beforeWindow().ConfigureAwait(false);
            }

            var window = await ReadAsync(source, offset + position, Math.Min(windowBytes, length - position), cancellationToken).ConfigureAwait(false);
            try
            {
                hash.AppendData(window);
                if (!received.Contains(index))
                {
                    await send(index, window).ConfigureAwait(false);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(window);
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task<byte[]> ReadAsync(IImportSourceBytes source, long offset, long length, CancellationToken cancellationToken)
    {
        var window = new byte[length];
        var stream = await source.OpenAsync(offset, length, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await stream.ReadExactlyAsync(window, cancellationToken).ConfigureAwait(false);
        }

        return window;
    }
}
