using System.Globalization;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.WebView.Tests.Reader;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.WebView.Tests.ReadingPane;

/// <summary>
/// 量測開信時間用的郵件資料庫：一個帳號一萬封郵件，每三封一個討論串，時間由現在往前每封相隔約一小時。
/// 最新的 <see cref="MessagesWithBody"/> 封已下載內文：偶數封是約 20 KB 的 HTML（含兩張以 <c>cid:</c> 參照的內嵌圖片），
/// 奇數封是帶引文的純文字；其餘只有標頭。每七封有一封未讀。內容固定，同一次建置每次產生的資料相同。
/// </summary>
internal static class ReadingCorpus
{
    public const int MessageCount = 10_000;

    public const int MessagesWithBody = 600;

    public const int MessagesPerThread = 3;

    private const int BatchSize = 50;

    private const string Self = "me@perf.example";

    private static readonly string[] Senders = ["王小明", "陳怡君", "林志豪", "張雅婷", "李建宏", "Alice Chen", "Bob Lee", "Carol Wu"];

    private static readonly string[] Topics = ["季度報告", "專案進度", "會議記錄", "預算審核", "產品規劃", "客戶回饋", "系統維護通知", "設計稿確認"];

    /// <summary>以產品的儲存元件寫入資料庫；容器必須已註冊郵件儲存並完成移轉。</summary>
    public static async Task WriteAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        MailStore store = services.GetRequiredService<MailStore>();
        ContentStore content = services.GetRequiredService<ContentStore>();
        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        (AccountId account, FolderId inbox) = await writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount(Self, "量測信箱", AccountProvider.Imap));
                return (id, store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox));
            },
            cancellationToken);

        // 由舊到新寫入：回覆寫入時它回覆的郵件已經存在，才會歸入同一個討論串
        int uid = 0;
        for (int end = MessageCount; end > 0; end -= BatchSize)
        {
            var batch = new List<(int Index, IncomingMessage Message, List<(string Section, StoredContent Content)> Parts)>();
            for (int index = end - 1; index >= Math.Max(0, end - BatchSize); index--)
            {
                var parts = new List<(string, StoredContent)>();
                IncomingMessage message = index < MessagesWithBody
                    ? await WithBodyAsync(index, now, content, parts)
                    : Header(index, now, [new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8", Size = 1200 }]);
                batch.Add((index, message, parts));
            }

            await writer.ExecuteAsync(
                WritePriority.Sync,
                ChangeOrigin.Sync,
                t =>
                {
                    foreach ((int index, IncomingMessage message, List<(string Section, StoredContent Content)> parts) in batch)
                    {
                        StoredMessage stored = store.WriteMessage(t, account, message);
                        store.UpsertPlacement(t, stored.Id, inbox, 1, ++uid, index % 7 == 0 ? PlacementFlagSet.None : PlacementFlagSet.Seen);
                        foreach ((string section, StoredContent part) in parts)
                        {
                            store.WritePartContent(t, stored.Id, section, part.Hash.Value, part.Length);
                        }

                        if (parts.Count > 0)
                        {
                            store.SetSnippet(t, stored.Id, Snippet(index));
                        }
                    }

                    return true;
                },
                cancellationToken);
        }
    }

    private static async Task<IncomingMessage> WithBodyAsync(int index, DateTimeOffset now, ContentStore content, List<(string Section, StoredContent Content)> parts)
    {
        if (index % 2 == 1)
        {
            parts.Add(("1", await content.WriteAsync(Encoding.UTF8.GetBytes(PlainText(index)))));
            return Header(index, now, [new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8", Size = parts[0].Content.Length }]);
        }

        var pictures = new List<(string ContentId, string FileName, byte[] Png)>();
        string html = ProcessModelMail.ThreadMessage(index, (name, png) =>
        {
            string contentId = string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileNameWithoutExtension(name)}@perf.example");
            pictures.Add((contentId, name, png));
            return "cid:" + contentId;
        });

        parts.Add(("1", await content.WriteAsync(Encoding.UTF8.GetBytes(html))));
        var structure = new List<MessagePart> { new("1", "text/html", PartRole.Body) { Charset = "utf-8", Size = parts[0].Content.Length } };
        for (int picture = 0; picture < pictures.Count; picture++)
        {
            string section = (picture + 2).ToString(CultureInfo.InvariantCulture);
            (string contentId, string fileName, byte[] png) = pictures[picture];
            parts.Add((section, await content.WriteAsync(png)));
            structure.Add(new MessagePart(section, "image/png", PartRole.Inline) { ContentId = $"<{contentId}>", FileName = fileName, Size = png.Length });
        }

        return Header(index, now, structure);
    }

    /// <summary>第 <paramref name="index"/> 封郵件（0 是最新的一封）；同一個討論串的三封中最舊的一封是第一封，另外兩封回覆它。</summary>
    private static IncomingMessage Header(int index, DateTimeOffset now, IReadOnlyList<MessagePart> parts)
    {
        int thread = index / MessagesPerThread;
        int root = (thread * MessagesPerThread) + MessagesPerThread - 1;
        DateTimeOffset received = now.AddMinutes(-(index * 53) - 5);
        string sender = Senders[index % Senders.Length];
        string subject = string.Create(CultureInfo.InvariantCulture, $"{Topics[thread % Topics.Length]} #{thread}");
        return new IncomingMessage
        {
            MessageIdHeader = MessageId(index),
            InReplyTo = index == root ? [] : [MessageId(root)],
            References = index == root ? [] : [MessageId(root)],
            Subject = index == root ? subject : "Re: " + subject,
            Addresses = new MessageAddresses
            {
                From = [new EmailAddress(sender, string.Create(CultureInfo.InvariantCulture, $"sender{index % Senders.Length}@example.com"))],
                To = [new EmailAddress("量測信箱", Self)],
            },
            Date = received,
            ReceivedAt = received,
            Size = 4096,
            Parts = parts,
        };
    }

    private static string PlainText(int index)
    {
        var text = new StringBuilder();
        text.Append("您好：\r\n\r\n");
        for (int line = 0; line < 8; line++)
        {
            text.Append(CultureInfo.InvariantCulture, $"第 {index} 封郵件的第 {line} 行內文，說明這次的進度與下一步的安排，請大家協助確認。\r\n");
        }

        text.Append("\r\n謝謝！\r\n\r\n");
        for (int line = 0; line < 6; line++)
        {
            text.Append(CultureInfo.InvariantCulture, $"> 上一封郵件的第 {line} 行，引用在回覆的最後。\r\n");
        }

        return text.ToString();
    }

    private static string Snippet(int index) => string.Create(CultureInfo.InvariantCulture, $"第 {index} 封郵件的內文摘要");

    private static string MessageId(int index) => string.Create(CultureInfo.InvariantCulture, $"<m{index}@perf.example>");
}
