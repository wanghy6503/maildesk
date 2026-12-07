using System.Text;
using MailDesk.Core.LocalArchive;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.LocalArchive;

/// <summary>
/// 本機封存測試的環境：記憶體中的郵件資料庫（郵件儲存是交易參與者）、暫存目錄中的內容檔案區與 EML 檔，以及匯入服務。
/// </summary>
internal sealed class ArchiveFixture : IDisposable
{
    public static readonly LocalArchiveNames Names = new("Local archive", "Imported");

    public ArchiveFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Content = new ContentStore(Path.Combine(Root, "content"), NullLogger<ContentStore>.Instance);
        Service = new LocalArchiveService(Mail.Storage, Mail.Storage, Mail.Store, Content, new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), NullLogger<LocalArchiveService>.Instance);
    }

    public MailFixture Mail { get; } = new();

    public string Root { get; }

    public ContentStore Content { get; }

    public LocalArchiveService Service { get; }

    /// <summary>在暫存目錄寫一個檔案，傳回它的絕對路徑。</summary>
    public string File(string name, string content) => File(name, Encoding.UTF8.GetBytes(content));

    public string File(string name, byte[] content)
    {
        string path = Path.Combine(Root, name);
        System.IO.File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>內容檔案區中一個雜湊的內容；不存在時為 <see langword="null"/>。</summary>
    public byte[]? Read(string hash)
    {
        if (!Content.TryOpenRead(ContentHash.Parse(hash), out Stream? stream))
        {
            return null;
        }

        using (stream)
        {
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    public Task<ArchiveImportResult> ImportAsync(params string[] paths) =>
        Service.ImportAsync([.. paths.Select(ArchiveImportItem.FromFile)], null, Names, cancellationToken: TestContext.Current.CancellationToken);

    public void Dispose()
    {
        Mail.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // 防毒或索引服務暫時開著檔案時留給系統清理暫存目錄
        }
    }
}

/// <summary>測試用的 EML 原始內容（CRLF 換行）。</summary>
internal static class Eml
{
    public static string Plain(string messageId, string subject = "Quarterly report", string body = "Hello from the archive.", string? inReplyTo = null) =>
        Lines(
        [
            "From: Alice <alice@example.com>",
            "To: Bob <bob@example.org>",
            $"Subject: {subject}",
            "Date: Tue, 01 Dec 2026 08:00:00 +0000",
            $"Message-ID: <{messageId}>",
            .. inReplyTo is null ? Array.Empty<string>() : [$"In-Reply-To: <{inReplyTo}>"],
            "MIME-Version: 1.0",
            "Content-Type: text/plain; charset=utf-8",
            "Content-Transfer-Encoding: quoted-printable",
            string.Empty,
            body,
        ]);

    /// <summary>
    /// 多部分：alternative（純文字與 HTML，HTML 在 related 中參照一張內嵌圖片）與一個 base64 的 PDF 附件。
    /// 部分編號：1.1 純文字、1.2.1 HTML、1.2.2 圖片、2 附件。
    /// </summary>
    public static string Rich(string messageId) =>
        Lines(
        [
            "From: Alice <alice@example.com>",
            "To: Bob <bob@example.org>",
            "Subject: Rich",
            "Date: Tue, 01 Dec 2026 08:00:00 +0000",
            $"Message-ID: <{messageId}>",
            "MIME-Version: 1.0",
            "Content-Type: multipart/mixed; boundary=\"outer\"",
            string.Empty,
            "--outer",
            "Content-Type: multipart/alternative; boundary=\"alt\"",
            string.Empty,
            "--alt",
            "Content-Type: text/plain; charset=utf-8",
            string.Empty,
            "Plain version",
            "--alt",
            "Content-Type: multipart/related; boundary=\"rel\"",
            string.Empty,
            "--rel",
            "Content-Type: text/html; charset=utf-8",
            string.Empty,
            "<p>HTML version <img src=\"cid:logo@example.com\"></p>",
            "--rel",
            "Content-Type: image/png",
            "Content-ID: <logo@example.com>",
            "Content-Transfer-Encoding: base64",
            string.Empty,
            Convert.ToBase64String(Png),
            "--rel--",
            "--alt--",
            "--outer",
            "Content-Type: application/pdf; name=\"report.pdf\"",
            "Content-Disposition: attachment; filename=\"report.pdf\"",
            "Content-Transfer-Encoding: base64",
            string.Empty,
            Convert.ToBase64String(Pdf),
            "--outer--",
            string.Empty,
        ]);

    /// <summary>一個 1×1 的 PNG。</summary>
    public static byte[] Png { get; } = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    public static byte[] Pdf { get; } = Encoding.ASCII.GetBytes("%PDF-1.4 test document");

    public static string Lines(string[] lines) => string.Join("\r\n", lines);
}
