using MimeKit;

namespace MailDesk.Integration.Tests;

/// <summary>以協定傳輸使用的 CRLF 換行序列化郵件，用來逐位元組比較郵件內容。</summary>
internal static class MimeBytes
{
    public static byte[] Of(MimeMessage message)
    {
        FormatOptions options = FormatOptions.Default.Clone();
        options.NewLineFormat = NewLineFormat.Dos;
        using var stream = new MemoryStream();
        message.WriteTo(options, stream);
        return stream.ToArray();
    }
}
