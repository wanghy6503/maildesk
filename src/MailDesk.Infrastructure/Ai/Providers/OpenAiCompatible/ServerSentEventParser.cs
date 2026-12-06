using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;

/// <summary>
/// 增量的 Server-Sent Events 解析器：只取出每個事件的 <c>data</c>。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>以位元組切行：<c>\n</c>、<c>\r\n</c>、<c>\r</c> 都是行尾，<c>\r</c> 與 <c>\n</c> 分在兩次 <see cref="Append"/> 時仍視為一個行尾。</description></item>
/// <item><description>一行完整之後才以 UTF-8 解碼，所以多位元組字元不論在哪一個位元組被切開都不會損壞（UTF-8 的多位元組序列中不會出現 <c>\r</c> 或 <c>\n</c>）；不合法的位元組換成 U+FFFD。</description></item>
/// <item><description>同一個事件的多行 <c>data:</c> 以 <c>\n</c> 連接；冒號後的第一個空白去掉；只有 <c>data</c> 而沒有冒號的行是空字串的一行。</description></item>
/// <item><description>空行送出事件；沒有任何 <c>data</c> 行的事件不送出。以 <c>:</c> 開頭的註解行與 <c>event</c>、<c>id</c>、<c>retry</c> 等其他欄位忽略；串流開頭的 UTF-8 BOM 去掉。</description></item>
/// <item><description>串流結束時還沒有以空行結束的事件不送出（它可能只收到一部分）。</description></item>
/// <item><description>一行或一個事件的資料超過 <see cref="MaxEventBytes"/> 時擲出 <see cref="InvalidDataException"/>，不無限制地累積不可信的輸入。</description></item>
/// </list>
/// 一個實例只解析一條串流，不是執行緒安全的。
/// </remarks>
public sealed class ServerSentEventParser
{
    /// <summary>一行或一個事件的資料的上限（位元組）。</summary>
    public const int MaxEventBytes = 8 * 1024 * 1024;

    private const int ReadBufferBytes = 16 * 1024;

    private readonly ArrayBufferWriter<byte> _line = new(256);
    private readonly StringBuilder _data = new();
    private bool _hasData;
    private bool _skipLineFeed;
    private bool _firstLine = true;

    /// <summary>
    /// 從 <paramref name="stream"/> 讀到結束，依序傳回每個事件的資料。
    /// 讀取的例外（例如連線中斷的 <see cref="IOException"/>）原樣擲出；之前已經完整的事件都已傳回。
    /// </summary>
    public static async IAsyncEnumerable<string> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var parser = new ServerSentEventParser();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ReadBufferBytes);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                foreach (string data in parser.Append(buffer.AsSpan(0, read)))
                {
                    yield return data;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>加入收到的位元組，傳回因此完整的事件的資料（依序；可能是空的）。</summary>
    public IReadOnlyList<string> Append(ReadOnlySpan<byte> bytes)
    {
        List<string>? events = null;
        while (!bytes.IsEmpty)
        {
            if (_skipLineFeed)
            {
                // 上一段以 \r 結束：緊接的 \n 屬於同一個行尾
                _skipLineFeed = false;
                if (bytes[0] == (byte)'\n')
                {
                    bytes = bytes[1..];
                    continue;
                }
            }

            int end = bytes.IndexOfAny((byte)'\r', (byte)'\n');
            if (end < 0)
            {
                AppendToLine(bytes);
                break;
            }

            AppendToLine(bytes[..end]);
            _skipLineFeed = bytes[end] == (byte)'\r';
            bytes = bytes[(end + 1)..];
            if (ProcessLine(_line.WrittenSpan) is { } data)
            {
                (events ??= []).Add(data);
            }

            _line.ResetWrittenCount();
        }

        return events ?? (IReadOnlyList<string>)[];
    }

    private void AppendToLine(ReadOnlySpan<byte> bytes)
    {
        if (_line.WrittenCount + bytes.Length > MaxEventBytes)
        {
            throw new InvalidDataException("A server-sent event line exceeds the size limit.");
        }

        _line.Write(bytes);
    }

    /// <summary>處理一行；空行送出事件時傳回它的資料。</summary>
    private string? ProcessLine(ReadOnlySpan<byte> line)
    {
        if (_firstLine)
        {
            _firstLine = false;
            if (line.StartsWith("﻿"u8))
            {
                line = line[3..];
            }
        }

        if (line.IsEmpty)
        {
            return Dispatch();
        }

        if (line[0] == (byte)':')
        {
            return null;
        }

        int colon = line.IndexOf((byte)':');
        ReadOnlySpan<byte> name = colon < 0 ? line : line[..colon];
        if (!name.SequenceEqual("data"u8))
        {
            return null;
        }

        ReadOnlySpan<byte> value = colon < 0 ? [] : line[(colon + 1)..];
        if (!value.IsEmpty && value[0] == (byte)' ')
        {
            value = value[1..];
        }

        if (_data.Length + value.Length > MaxEventBytes)
        {
            throw new InvalidDataException("A server-sent event exceeds the size limit.");
        }

        if (_hasData)
        {
            _data.Append('\n');
        }

        _data.Append(Encoding.UTF8.GetString(value));
        _hasData = true;
        return null;
    }

    private string? Dispatch()
    {
        if (!_hasData)
        {
            return null;
        }

        string data = _data.ToString();
        _data.Clear();
        _hasData = false;
        return data;
    }
}
