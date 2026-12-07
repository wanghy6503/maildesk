using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Rendering;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.Preview;

/// <summary>附件預覽的文字解碼：與內文相同的字元集規則；開啟的郵件檔（負數識別碼）與沒有郵件儲存時沒有宣告的字元集。</summary>
public sealed class AttachmentTextReaderTests
{
    private readonly AttachmentTextReader _reader = new(new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), reader: null);

    [Fact]
    public void Text_is_decoded_with_the_declared_charset()
    {
        Assert.Equal("中文", _reader.Decode(new byte[] { 0xA4, 0xA4, 0xA4, 0xE5 }, "big5", new MessageId(1), "2"));
    }

    [Fact]
    public void Without_a_declaration_valid_utf8_is_utf8_and_anything_else_is_windows_1252()
    {
        Assert.Equal("沒有宣告", _reader.Decode(Encoding.UTF8.GetBytes("沒有宣告"), null, new MessageId(1), "2"));
        Assert.Equal("café", _reader.Decode(new byte[] { 0x63, 0x61, 0x66, 0xE9 }, null, new MessageId(1), "2"));
    }

    [Fact]
    public void Utf8_content_declared_as_a_legacy_charset_is_still_decoded_as_utf8()
    {
        Assert.Equal("繁體中文", _reader.Decode(Encoding.UTF8.GetBytes("繁體中文"), "big5", new MessageId(1), "2"));
    }

    [Fact]
    public async Task A_message_file_or_a_profile_without_mail_storage_has_no_declared_charset()
    {
        Assert.Null(await _reader.GetDeclaredCharsetAsync(new MessageId(-1), "2", TestContext.Current.CancellationToken));
        Assert.Null(await _reader.GetDeclaredCharsetAsync(new MessageId(5), "2", TestContext.Current.CancellationToken));
    }
}
