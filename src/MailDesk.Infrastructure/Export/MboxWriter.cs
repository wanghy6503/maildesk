using System.Globalization;
using System.Text;

namespace MailDesk.Infrastructure.Export;

/// <summary>
/// 寫出 mboxrd 格式：每封郵件以一行 <c>From &lt;寄件者&gt; &lt;時間&gt;</c> 開始，郵件中以零個或多個 <c>&gt;</c> 加上 <c>From </c>
/// 開頭的每一行都再加上一個 <c>&gt;</c>，郵件之後是一個空行。郵件其餘的位元組與換行方式（CRLF 或 LF）都不改變，
/// 讀取的一方去掉一個 <c>&gt;</c> 就得到原件。
/// </summary>
public static class MboxWriter
{
    private static readonly byte[] FromPrefix = "From "u8.ToArray();

    /// <summary>把一封郵件以 mboxrd 的格式附加到 <paramref name="mbox"/>。</summary>
    /// <param name="mbox">mbox 檔的串流。</param>
    /// <param name="message">郵件的原始內容。</param>
    /// <param name="sender">分隔行的寄件者位址；沒有或含有空白時以 <c>MAILER-DAEMON</c> 代替。</param>
    /// <param name="received">分隔行的時間（以 UTC 的 asctime 格式寫出）。</param>
    /// <param name="cancellationToken">取消。</param>
    public static async Task AppendAsync(Stream mbox, ReadOnlyMemory<byte> message, string? sender, DateTimeOffset received, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mbox);
        byte[] newline = UsesCrLf(message.Span) ? "\r\n"u8.ToArray() : "\n"u8.ToArray();
        string from = string.IsNullOrWhiteSpace(sender) || sender.Any(char.IsWhiteSpace) ? "MAILER-DAEMON" : sender.Trim();
        string separator = string.Create(CultureInfo.InvariantCulture, $"From {from} {AscTime(received.UtcDateTime)}");
        await mbox.WriteAsync(Encoding.ASCII.GetBytes(separator), cancellationToken).ConfigureAwait(false);
        await mbox.WriteAsync(newline, cancellationToken).ConfigureAwait(false);

        int start = 0;
        while (start < message.Length)
        {
            int end = message.Span[start..].IndexOf((byte)'\n');
            int next = end < 0 ? message.Length : start + end + 1;
            ReadOnlyMemory<byte> line = message[start..next];
            if (NeedsQuoting(line.Span))
            {
                await mbox.WriteAsync(">"u8.ToArray(), cancellationToken).ConfigureAwait(false);
            }

            await mbox.WriteAsync(line, cancellationToken).ConfigureAwait(false);
            start = next;
        }

        // 郵件之後一定有一個空行；沒有以換行結尾的郵件先補上換行
        if (message.Length > 0 && message.Span[^1] != (byte)'\n')
        {
            await mbox.WriteAsync(newline, cancellationToken).ConfigureAwait(false);
        }

        await mbox.WriteAsync(newline, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>以零個或多個 <c>&gt;</c> 加上 <c>From </c> 開頭的行。</summary>
    internal static bool NeedsQuoting(ReadOnlySpan<byte> line)
    {
        int index = 0;
        while (index < line.Length && line[index] == (byte)'>')
        {
            index++;
        }

        return line[index..].StartsWith(FromPrefix);
    }

    /// <summary>C 語言 asctime 的格式，例如 <c>Tue Dec  1 08:00:00 2026</c>（日期以空白補到兩位）。</summary>
    internal static string AscTime(DateTime utc) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{utc.ToString("ddd MMM", CultureInfo.InvariantCulture)} {utc.Day,2} {utc.ToString("HH:mm:ss yyyy", CultureInfo.InvariantCulture)}");

    private static bool UsesCrLf(ReadOnlySpan<byte> message)
    {
        int index = message.IndexOf((byte)'\n');
        return index > 0 && message[index - 1] == (byte)'\r';
    }
}
