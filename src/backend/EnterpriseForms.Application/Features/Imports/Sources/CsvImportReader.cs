using System.Buffers;
using System.Globalization;
using System.Text;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Sources;

/// <summary>
/// Phase C13 WP2 (WP-0 §3.1, §3.11): the strict RFC 4180 reader of a CSV source. UTF-8 with or without a BOM; a header row is required; comma
/// separator; double-quote quoting with <c>""</c> as the escape; quoted fields may contain CR and LF; CRLF, LF or CR line breaks; an optional
/// final line break; a completely blank last line is ignored. The reader is a byte-level state machine (the delimiters are ASCII, so no
/// multi-byte UTF-8 sequence can contain one); each cell is decoded strictly once complete. Memory is bounded by the line limit for the record
/// being read plus the parsed result, which the row, column and source limits bound.
/// <para>Refusals (<see cref="ImportSourceErrorCodes.Malformed"/>): a quote inside an unquoted field, text after a closing quote, an unterminated
/// quote, invalid UTF-8, a NUL character, duplicate headers (after NFC, ordinal; so an empty header is allowed once), a data row whose cell
/// count differs from the header's. Limits (<see cref="ImportSourceErrorCodes.LimitExceeded"/>): source bytes, columns, physical record bytes
/// (including quoted line breaks, excluding the terminating line break) and data rows. A refusal names the row (0 = the header row, data rows
/// from 1) and the 0-based column, never a value.</para>
/// No formula is evaluated: cells are opaque text.
/// </summary>
public static class CsvImportReader
{
    private const int BufferSize = 64 * 1024;

    private static ReadOnlySpan<byte> ByteOrderMark => [0xEF, 0xBB, 0xBF];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private enum State
    {
        FieldStart,
        Unquoted,
        Quoted,
        QuoteInQuoted,
    }

    public static ImportParsedSource Read(Stream utf8, ImportSourceLimits limits)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        ArgumentNullException.ThrowIfNull(limits);
        var parser = new Parser(limits);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            // The first read holds at least three bytes (unless the source is shorter) so a BOM is recognized as a whole.
            var read = utf8.ReadAtLeast(buffer.AsSpan(0, BufferSize), 3, throwOnEndOfStream: false);
            long total = 0;
            var span = buffer.AsSpan(0, read);
            if (span.StartsWith(ByteOrderMark))
            {
                span = span[ByteOrderMark.Length..];
            }

            while (read > 0)
            {
                total += read;
                if (total > limits.MaximumTextSourceBytes)
                {
                    throw new ImportSourceException(ImportSourceErrorCodes.LimitExceeded, "the CSV source exceeds the maximum source size");
                }

                parser.Feed(span);
                read = utf8.Read(buffer, 0, BufferSize);
                span = buffer.AsSpan(0, read);
            }

            return parser.Finish();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private sealed class Parser(ImportSourceLimits limits)
    {
        private readonly List<string> cells = [];
        private readonly List<ImportSourceRecord> records = [];
        private byte[] field = new byte[256];
        private int fieldLength;
        private bool fieldQuoted;
        private long recordBytes;
        private bool afterCarriageReturn;
        private State state = State.FieldStart;
        private List<string>? headers;
        private bool pendingBlank;
        private bool firstFieldQuoted;

        private int RecordNumber => headers is null ? 0 : records.Count + (pendingBlank ? 2 : 1);

        public void Feed(ReadOnlySpan<byte> data)
        {
            foreach (var b in data)
            {
                Consume(b);
            }
        }

        private void Consume(byte b)
        {
            if (b == 0)
            {
                throw Malformed("the CSV source contains a NUL character", ColumnIndex);
            }

            if (afterCarriageReturn)
            {
                afterCarriageReturn = false;
                if (b == (byte)'\n')
                {
                    return;
                }
            }

            switch (state)
            {
                case State.FieldStart:
                    if (b == (byte)'"')
                    {
                        CountByte();
                        fieldQuoted = true;
                        state = State.Quoted;
                    }
                    else if (b == (byte)',')
                    {
                        CountByte();
                        EndField();
                    }
                    else if (b is (byte)'\r' or (byte)'\n')
                    {
                        EndField();
                        EndRecord();
                        afterCarriageReturn = b == (byte)'\r';
                    }
                    else
                    {
                        Append(b);
                        state = State.Unquoted;
                    }

                    break;
                case State.Unquoted:
                    if (b == (byte)'"')
                    {
                        throw Malformed("a quote appears inside an unquoted field", ColumnIndex);
                    }

                    if (b == (byte)',')
                    {
                        CountByte();
                        EndField();
                        state = State.FieldStart;
                    }
                    else if (b is (byte)'\r' or (byte)'\n')
                    {
                        EndField();
                        EndRecord();
                        state = State.FieldStart;
                        afterCarriageReturn = b == (byte)'\r';
                    }
                    else
                    {
                        Append(b);
                    }

                    break;
                case State.Quoted:
                    if (b == (byte)'"')
                    {
                        CountByte();
                        state = State.QuoteInQuoted;
                    }
                    else
                    {
                        Append(b);
                    }

                    break;
                case State.QuoteInQuoted:
                    if (b == (byte)'"')
                    {
                        Append(b);
                        state = State.Quoted;
                    }
                    else if (b == (byte)',')
                    {
                        CountByte();
                        EndField();
                        state = State.FieldStart;
                    }
                    else if (b is (byte)'\r' or (byte)'\n')
                    {
                        EndField();
                        EndRecord();
                        state = State.FieldStart;
                        afterCarriageReturn = b == (byte)'\r';
                    }
                    else
                    {
                        throw Malformed("text follows a closing quote", ColumnIndex);
                    }

                    break;
            }
        }

        public ImportParsedSource Finish()
        {
            switch (state)
            {
                case State.Quoted:
                    throw Malformed("a quoted field is not terminated", ColumnIndex);
                case State.Unquoted or State.QuoteInQuoted:
                    EndField();
                    EndRecord();
                    break;
                case State.FieldStart when cells.Count > 0:
                    // The record ends with a separator: its last cell is empty.
                    EndField();
                    EndRecord();
                    break;
            }

            // A completely blank last line is ignored (pendingBlank is dropped).
            if (headers is null)
            {
                throw Malformed("a header row is required", null);
            }

            return new ImportParsedSource(ImportSourceFormats.Csv, headers.Count, headers, records, null);
        }

        private int ColumnIndex => cells.Count;

        private void CountByte()
        {
            recordBytes++;
            if (recordBytes > limits.MaximumCsvLineBytes)
            {
                throw new ImportSourceException(ImportSourceErrorCodes.LimitExceeded, "a CSV record exceeds the maximum line length", RecordNumber);
            }
        }

        private void Append(byte b)
        {
            CountByte();
            if (fieldLength == field.Length)
            {
                Array.Resize(ref field, field.Length * 2);
            }

            field[fieldLength++] = b;
        }

        private void EndField()
        {
            if (cells.Count >= limits.MaximumCsvColumns)
            {
                throw new ImportSourceException(ImportSourceErrorCodes.LimitExceeded, "a CSV record exceeds the maximum number of columns", RecordNumber, cells.Count);
            }

            string text;
            try
            {
                text = StrictUtf8.GetString(field, 0, fieldLength);
            }
            catch (DecoderFallbackException)
            {
                throw Malformed("a CSV cell is not valid UTF-8", cells.Count);
            }

            cells.Add(text.Normalize(NormalizationForm.FormC));
            if (cells.Count == 1)
            {
                firstFieldQuoted = fieldQuoted;
            }

            Array.Clear(field, 0, fieldLength);
            fieldLength = 0;
            fieldQuoted = false;
        }

        private void EndRecord()
        {
            // A blank line: one empty, unquoted cell (a quoted "" is a value, not a blank line).
            var blank = cells.Count == 1 && cells[0].Length == 0 && !firstFieldQuoted;
            recordBytes = 0;
            if (headers is null)
            {
                Header();
                return;
            }

            if (pendingBlank)
            {
                // A blank line that was not the last line is an ordinary row of one empty cell.
                pendingBlank = false;
                AddRow([string.Empty]);
            }

            if (blank)
            {
                pendingBlank = true;
                cells.Clear();
                return;
            }

            AddRow([.. cells]);
            cells.Clear();
        }

        private void Header()
        {
            var normalized = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < cells.Count; i++)
            {
                if (!normalized.Add(cells[i]))
                {
                    throw Malformed("the CSV header row contains a duplicate header", i, 0);
                }
            }

            headers = [.. cells];
            cells.Clear();
        }

        private void AddRow(string[] row)
        {
            var rowNumber = records.Count + 1;
            if (rowNumber > limits.MaximumItems)
            {
                throw new ImportSourceException(ImportSourceErrorCodes.LimitExceeded, "the CSV source exceeds the maximum number of rows", rowNumber);
            }

            if (row.Length != headers!.Count)
            {
                throw Malformed("a CSV row has a different number of cells than the header row", null, rowNumber);
            }

            var values = new ImportSourceValue[row.Length];
            for (var i = 0; i < row.Length; i++)
            {
                values[i] = new ImportSourceValue(i.ToString(CultureInfo.InvariantCulture), ImportSourceValueKind.Text, row[i]);
            }

            records.Add(new ImportSourceRecord(rowNumber, null, null, null, null, values, [], [], [], false));
        }

        private ImportSourceException Malformed(string detail, int? column, int? row = null) =>
            new(ImportSourceErrorCodes.Malformed, detail, row ?? RecordNumber, column);
    }
}
