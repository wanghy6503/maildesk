using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Infrastructure.Tests.Mime.Composing;

/// <summary>
/// 組裝測試的環境：暫存的內容檔案區，以及以遞增的位元組作為亂數、分界因此固定的組裝。
/// </summary>
internal sealed class AssemblyFixture : IDisposable
{
    /// <summary>凍結的時間：台北時間 2026-12-05 09:30。</summary>
    public static readonly DateTimeOffset FrozenAt = new(2026, 12, 5, 9, 30, 0, TimeSpan.FromHours(8));

    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private byte _next;

    public AssemblyFixture()
    {
        Directory.CreateDirectory(_scratch);
        Content = new ContentStore(ProfileLayout.Resolve(_scratch).ContentDirectory, NullLogger<ContentStore>.Instance);
        Assembler = new MessageAssembler(Content, Fill);
    }

    public ContentStore Content { get; }

    public MessageAssembler Assembler { get; }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    public byte[] Assemble(MessageAssembly message) => Assembler.Assemble(message, Token).Bytes;

    /// <summary>把內容寫入內容檔案區，傳回指向它的內容來源。</summary>
    public async Task<AttachmentContent> StoreAsync(byte[] bytes)
    {
        StoredContent stored = await Content.WriteAsync(bytes, Token);
        return AttachmentContent.FromStore(stored.Hash);
    }

    private void Fill(Span<byte> buffer)
    {
        for (int index = 0; index < buffer.Length; index++)
        {
            buffer[index] = _next++;
        }
    }
}

/// <summary>組裝測試的樣本與檢查。</summary>
internal static class AssemblyTesting
{
    public static readonly MessageSender Sender = new("王小明", "xiaoming.wang@example.com", "replies@example.com");

    /// <summary>1 × 1 的透明 PNG。</summary>
    public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    public static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n%fictional report\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n");

    /// <summary>一封 HTML 回覆的基本輸入：兩位收件者、一位副本、一位密件副本，中文主旨與名稱。</summary>
    public static MessageAssembly Reply(DraftFormat format = DraftFormat.Html) => new()
    {
        Purpose = MessageAssemblyPurpose.Submission,
        From = Sender,
        Recipients = new DraftAddresses(
            [new EmailAddress("李小華", "xiaohua.li@example.org"), new EmailAddress(null, "bob@example.org")],
            [new EmailAddress("Carol Example", "carol@example.net")],
            [new EmailAddress("密件收件者", "hidden@example.net")]),
        Subject = "Re: 第三季營運報告",
        MessageId = "<abcdefghijklmnopqrstuvwxyz@example.com>",
        InReplyTo = "source1@example.org",
        References = ["root@example.org", "source1@example.org"],
        Date = AssemblyFixture.FrozenAt,
        Format = format,
        Html = "<div dir=\"auto\"><div>附件是更新後的報告，請在週五前回覆。</div><div>謝謝！</div></div>",
        Text = "附件是更新後的報告，請在週五前回覆。\n謝謝！",
    };

    /// <summary>一封要以附件轉寄的原始郵件（CRLF，內文是 8 位元的 UTF-8）。</summary>
    public static byte[] OriginalMessage() => Encoding.UTF8.GetBytes(
        "From: Alice Chen <alice@example.net>\r\n"
        + "To: xiaoming.wang@example.com\r\n"
        + "Subject: =?utf-8?b?6KGM5LqL5pel5pqm?=\r\n"
        + "Date: Mon, 30 Nov 2026 10:00:00 +0800\r\n"
        + "Message-ID: <original@example.net>\r\n"
        + "MIME-Version: 1.0\r\n"
        + "Content-Type: text/plain; charset=utf-8\r\n"
        + "Content-Transfer-Encoding: 8bit\r\n"
        + "\r\n"
        + "下週的行事曆如下。\r\n");

    /// <summary>
    /// 與簽入的黃金樣本逐位元組比較。樣本存放在原始碼樹的 <c>Golden</c> 資料夾；
    /// 設定環境變數 <c>MAILDESK_UPDATE_SNAPSHOTS=1</c> 時改為寫入實際的結果，檢查差異後再簽入。
    /// </summary>
    public static void AssertGolden(string name, byte[] actual, [CallerFilePath] string callerPath = "")
    {
        string path = Path.Combine(Path.GetDirectoryName(callerPath)!, "Golden", name + ".eml");
        if (Environment.GetEnvironmentVariable("MAILDESK_UPDATE_SNAPSHOTS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"The golden sample {name} does not exist; run the tests with MAILDESK_UPDATE_SNAPSHOTS=1 to create it, then review it.");
        byte[] expected = File.ReadAllBytes(path);
        Assert.Equal(Encoding.ASCII.GetString(expected), Encoding.ASCII.GetString(actual));
        Assert.Equal(expected, actual);
    }

    public static MimeMessage Parse(byte[] bytes) => MimeMessage.Load(new MemoryStream(bytes), TestContext.Current.CancellationToken);

    /// <summary>部分解除傳輸編碼後的位元組。</summary>
    public static byte[] Decoded(MimePart part)
    {
        using var output = new MemoryStream();
        part.Content!.DecodeTo(output, TestContext.Current.CancellationToken);
        return output.ToArray();
    }

    public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>以 CRLF 分開的每一行（最後一個 CRLF 之後的空字串不算）。</summary>
    public static string[] Lines(byte[] bytes)
    {
        string text = Encoding.ASCII.GetString(bytes);
        return text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2].Split("\r\n") : text.Split("\r\n");
    }

    /// <summary>郵件標頭（第一個空行之前）的文字。</summary>
    public static string Headers(byte[] bytes)
    {
        string text = Encoding.ASCII.GetString(bytes);
        return text[..text.IndexOf("\r\n\r\n", StringComparison.Ordinal)];
    }

    /// <summary>MIME 樹的結構，例如 <c>multipart/mixed(multipart/alternative(text/plain,text/html),application/pdf)</c>。</summary>
    public static string Structure(MimeEntity? entity) => entity switch
    {
        Multipart multipart => $"{multipart.ContentType.MimeType}({string.Join(",", multipart.Select(Structure))})",
        null => "(none)",
        _ => entity.ContentType.MimeType,
    };
}
