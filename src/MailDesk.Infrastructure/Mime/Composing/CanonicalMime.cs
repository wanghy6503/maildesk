using MimeKit;

namespace MailDesk.Infrastructure.Mime.Composing;

/// <summary>
/// 規範形式的 MIME 位元組：MailKit 寄送與附加時不會改寫的形式，所以線路上、寄件備份中與快照的位元組完全相同。
/// </summary>
public static class CanonicalMime
{
    /// <summary>每行（不含 CRLF）最多的位元組數。</summary>
    public const int MaxLineLength = 998;

    /// <summary>序列化規範形式使用的選項：CRLF 換行，並確保以換行結尾。每次傳回新的物件，呼叫端可以自行調整。</summary>
    public static FormatOptions CreateFormatOptions()
    {
        FormatOptions options = FormatOptions.Default.Clone();
        options.NewLineFormat = NewLineFormat.Dos;
        options.EnsureNewLine = true;
        options.International = false;
        return options;
    }

    /// <summary>
    /// 檢查 <paramref name="bytes"/> 是否為規範形式：每個位元組都是 1 ～ 127 的 ASCII、換行一律是 CRLF、
    /// 每行不超過 <see cref="MaxLineLength"/> 位元組、以 CRLF 結尾，而且以 MimeKit 解析後以 <see cref="CreateFormatOptions"/>
    /// 重新序列化逐位元組相同。
    /// </summary>
    /// <param name="bytes">要檢查的位元組。</param>
    /// <param name="problem">不是規範形式時的原因（英文，不含郵件的內容）；是時為 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消。</param>
    public static bool IsCanonical(ReadOnlyMemory<byte> bytes, out string? problem, CancellationToken cancellationToken = default)
    {
        problem = CheckLines(bytes.Span) ?? CheckRoundTrip(bytes, cancellationToken);
        return problem is null;
    }

    private static string? CheckLines(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 2 || bytes[^2] != '\r' || bytes[^1] != '\n')
        {
            return "The message does not end with CRLF.";
        }

        int lineStart = 0;
        for (int index = 0; index < bytes.Length; index++)
        {
            byte value = bytes[index];
            if (value is 0 or > 127)
            {
                return $"Byte {index} is not 7-bit ASCII.";
            }

            if (value == '\r')
            {
                if (index + 1 >= bytes.Length || bytes[index + 1] != '\n')
                {
                    return $"Byte {index} is a bare CR.";
                }

                if (index - lineStart > MaxLineLength)
                {
                    return $"The line at byte {lineStart} is longer than {MaxLineLength} bytes.";
                }

                index++;
                lineStart = index + 1;
            }
            else if (value == '\n')
            {
                return $"Byte {index} is a bare LF.";
            }
        }

        return null;
    }

    private static string? CheckRoundTrip(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        using var input = new MemoryStream(bytes.ToArray(), writable: false);
        MimeMessage parsed = MimeMessage.Load(input, cancellationToken);
        using var output = new MemoryStream(bytes.Length);
        parsed.WriteTo(CreateFormatOptions(), output, cancellationToken);
        return output.GetBuffer().AsSpan(0, (int)output.Length).SequenceEqual(bytes.Span)
            ? null
            : "The message does not reserialize to the same bytes.";
    }
}
