namespace MailDesk.ProtocolTesting.Net;

/// <summary>
/// 從串流逐行讀取以行為單位的協定資料，並能精確讀取指定長度的位元組（IMAP literal、郵件內容）。
/// 行與位元組都原封不動回傳，呼叫端可以逐位元組轉送，不會因為重新編碼而改變對話內容。
/// </summary>
internal sealed class ProtocolReader(Stream stream)
{
    // 正常的協定行遠小於此；超過代表對方送來的不是行導向的資料，繼續緩衝只會耗盡記憶體
    private const int MaxLineLength = 4 * 1024 * 1024;

    private byte[] _buffer = new byte[16 * 1024];
    private int _start;
    private int _end;

    /// <summary>
    /// 讀取一行，回傳的位元組包含行尾的 LF（或 CRLF）。串流結束時回傳 <see langword="null"/>；
    /// 若結束前殘留沒有行尾的資料，先把殘留資料當成最後一行回傳。
    /// </summary>
    public async Task<byte[]?> ReadLineAsync(CancellationToken cancellationToken)
    {
        int scanned = 0;
        while (true)
        {
            int newline = Array.IndexOf(_buffer, (byte)'\n', _start + scanned, _end - _start - scanned);
            if (newline >= 0)
            {
                byte[] line = _buffer.AsSpan(_start, newline + 1 - _start).ToArray();
                _start = newline + 1;
                return line;
            }

            scanned = _end - _start;
            if (scanned > MaxLineLength)
            {
                throw new InvalidDataException($"Protocol line exceeds {MaxLineLength} bytes.");
            }

            if (!await FillAsync(cancellationToken))
            {
                if (_end == _start)
                {
                    return null;
                }

                byte[] rest = _buffer.AsSpan(_start, _end - _start).ToArray();
                _start = _end;
                return rest;
            }
        }
    }

    /// <summary>
    /// 精確讀取 <paramref name="count"/> 個位元組；串流在讀滿之前結束時擲出 <see cref="EndOfStreamException"/>。
    /// </summary>
    public async Task<byte[]> ReadExactAsync(long count, CancellationToken cancellationToken)
    {
        if (count > Array.MaxLength)
        {
            throw new InvalidDataException($"Literal of {count} bytes is too large to buffer.");
        }

        byte[] result = new byte[count];
        int filled = Math.Min((int)count, _end - _start);
        _buffer.AsSpan(_start, filled).CopyTo(result);
        _start += filled;

        while (filled < count)
        {
            int read = await stream.ReadAsync(result.AsMemory(filled), cancellationToken);
            if (read == 0)
            {
                throw new EndOfStreamException($"Stream ended after {filled} of {count} bytes.");
            }

            filled += read;
        }

        return result;
    }

    private async Task<bool> FillAsync(CancellationToken cancellationToken)
    {
        if (_start > 0)
        {
            _buffer.AsSpan(_start, _end - _start).CopyTo(_buffer);
            _end -= _start;
            _start = 0;
        }

        if (_end == _buffer.Length)
        {
            Array.Resize(ref _buffer, _buffer.Length * 2);
        }

        int read = await stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken);
        _end += read;
        return read > 0;
    }
}
