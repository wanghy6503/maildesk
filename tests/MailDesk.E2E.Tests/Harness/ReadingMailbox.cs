using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.E2E.Tests.Harness;

/// <summary>
/// 一個專門給閱讀窗格用的小郵件資料庫：一個討論串，其中最新的一封是 HTML 郵件，
/// 帶一張已下載的內嵌圖片、一張無法連線的遠端圖片、一個追蹤像素與一個已下載的附件。
/// </summary>
/// <remarks>
/// 遠端圖片與追蹤像素都指向 <c>.invalid</c> 網域：它保證不會解析，代取因此一定維持佔位，
/// 測試不會因為執行環境有沒有網路而得到不同的結果。
/// </remarks>
internal static class ReadingMailbox
{
    public const string AccountName = "閱讀測試";
    public const string AccountAddress = "me@reader.example";

    /// <summary>HTML 郵件的寄件者；遠端內容的放行以這個位址保存。</summary>
    public const string SenderAddress = "studio@reader.example";

    public const string SenderName = "晨曦設計工作室";

    public const string Subject = "首頁視覺提案";

    /// <summary>內嵌圖片的顏色；截圖以它確認圖片確實顯示在卡片中。</summary>
    public static readonly (byte Red, byte Green, byte Blue) PictureColor = (0x14, 0xA0, 0x4C);

    /// <summary>內嵌圖片的尺寸（CSS 像素，與框架中的寬高屬性相同）。</summary>
    public const int PictureWidth = 320;

    public const int PictureHeight = 180;

    public const string AttachmentName = "報價單.pdf";

    public const string RemoteImageHost = "images.reader.invalid";

    /// <summary>附件的內容；另存之後以它逐位元組比對。</summary>
    public static readonly byte[] AttachmentContent =
        Encoding.ASCII.GetBytes("%PDF-1.4\n% MailDesk end-to-end attachment\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n");

    private const string FirstMessageId = "<reader-1@reader.example>";
    private const string SecondMessageId = "<reader-2@reader.example>";

    /// <summary>HTML 郵件的內文；內嵌圖片以 <c>cid:</c> 參照已下載的部分。</summary>
    public static string Html { get; } = $"""
        <div style="font-family:sans-serif;line-height:1.7">
          <p>雨晴您好：</p>
          <p>附上首頁的視覺方向，完整說明在附件中。</p>
          <p><img src="cid:hero@reader.example" width="{PictureWidth}" height="{PictureHeight}" alt="首頁視覺"></p>
          <p>另外這是官網上的形象照：</p>
          <p><img src="https://{RemoteImageHost}/hero-2027.png" width="240" height="120" alt="形象照"></p>
          <img src="https://track.reader.invalid/open?id=7b2c" width="1" height="1" alt="">
          <p>再麻煩您回覆，謝謝！</p>
        </div>
        """;

    /// <summary>在 <paramref name="profileDirectory"/> 建立郵件資料庫；目錄中不得已有資料庫。</summary>
    public static void Create(string profileDirectory)
    {
        ProfileLayout layout = ProfileLayout.Resolve(profileDirectory);
        var connections = new StorageConnectionFactory(layout.DatabaseFile);
        new MigrationRunner(connections, layout.BackupsDirectory, StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();

        var content = new ContentStore(layout.ContentDirectory, NullLogger<ContentStore>.Instance);
        var store = new MailStore(TimeProvider.System);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        StoredContent plain = Write(content, Encoding.UTF8.GetBytes("想請你們先出兩個方向就好，下週三開會時一起看。"));
        StoredContent html = Write(content, Encoding.UTF8.GetBytes(Html));
        StoredContent picture = Write(content, SolidPng(PictureWidth, PictureHeight, PictureColor));
        StoredContent attachment = Write(content, AttachmentContent);

        using (var writer = new StorageWriter(connections, [store, new SearchIndex(content)], TimeProvider.System, NullLogger<StorageWriter>.Instance))
        {
            (AccountId account, FolderId inbox) = Run(writer, t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount(AccountAddress, AccountName, AccountProvider.Imap));
                FolderId inboxFolder = store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                store.UpsertCollection(t, id, CollectionKind.Folder, "Drafts", "/", CollectionRole.Drafts);
                store.UpsertCollection(t, id, CollectionKind.Folder, "Sent Items", "/", CollectionRole.Sent);
                store.UpsertCollection(t, id, CollectionKind.Folder, "Junk", "/", CollectionRole.Junk);
                store.UpsertCollection(t, id, CollectionKind.Folder, "Trash", "/", CollectionRole.Trash);
                return (id, inboxFolder);
            });

            Run(writer, t =>
            {
                StoredMessage first = store.WriteMessage(t, account, First(now));
                store.UpsertPlacement(t, first.Id, inbox, 1, 1, PlacementFlagSet.Seen);
                store.WritePartContent(t, first.Id, "1", plain.Hash.Value, plain.Length);
                store.SetSnippet(t, first.Id, "想請你們先出兩個方向就好");

                StoredMessage second = store.WriteMessage(t, account, Second(now));
                store.UpsertPlacement(t, second.Id, inbox, 1, 2, PlacementFlagSet.Seen);
                store.WritePartContent(t, second.Id, "1", html.Hash.Value, html.Length);
                store.WritePartContent(t, second.Id, "2", picture.Hash.Value, picture.Length);
                store.WritePartContent(t, second.Id, "3", attachment.Hash.Value, attachment.Length);
                store.SetSnippet(t, second.Id, "附上首頁的視覺方向");
                return true;
            });
        }

        SqliteConnection.ClearAllPools();
    }

    /// <summary>單一顏色的 PNG：8 位元 RGB、不交錯、每列不使用預測濾波。</summary>
    public static byte[] SolidPng(int width, int height, (byte Red, byte Green, byte Blue) color)
    {
        byte[] row = new byte[width * 3];
        for (int x = 0; x < width; x++)
        {
            row[x * 3] = color.Red;
            row[(x * 3) + 1] = color.Green;
            row[(x * 3) + 2] = color.Blue;
        }

        using var output = new MemoryStream();
        output.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);

        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;
        WriteChunk(output, "IHDR", header);

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                zlib.WriteByte(0);
                zlib.Write(row);
            }
        }

        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static IncomingMessage First(DateTimeOffset now) => new()
    {
        MessageIdHeader = FirstMessageId,
        Subject = Subject,
        Addresses = new MessageAddresses
        {
            From = [new EmailAddress("林雨晴", AccountAddress)],
            To = [new EmailAddress(SenderName, SenderAddress)],
        },
        Date = now.AddHours(-3),
        ReceivedAt = now.AddHours(-3),
        Size = 1024,
        Parts = [new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8", Size = 128 }],
    };

    private static IncomingMessage Second(DateTimeOffset now) => new()
    {
        MessageIdHeader = SecondMessageId,
        InReplyTo = [FirstMessageId],
        References = [FirstMessageId],
        Subject = "Re: " + Subject,
        Addresses = new MessageAddresses
        {
            From = [new EmailAddress(SenderName, SenderAddress)],
            To = [new EmailAddress("林雨晴", AccountAddress)],
        },
        Date = now.AddMinutes(-20),
        ReceivedAt = now.AddMinutes(-20),
        Size = 8192,
        Parts =
        [
            new MessagePart("1", "text/html", PartRole.Body) { Charset = "utf-8", Size = 2048 },
            new MessagePart("2", "image/png", PartRole.Inline) { ContentId = "<hero@reader.example>", FileName = "hero.png", Size = 4096 },
            new MessagePart("3", "application/pdf", PartRole.Attachment) { FileName = AttachmentName, Size = AttachmentContent.Length },
        ],
    };

    private static StoredContent Write(ContentStore content, byte[] bytes) =>
        content.WriteAsync(bytes).GetAwaiter().GetResult();

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        output.Write(typeBytes);
        output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32([.. typeBytes, .. data]));
        output.Write(number);
    }

    private static uint Crc32(byte[] bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }

    private static T Run<T>(StorageWriter writer, Func<IWriteTransaction, T> work) =>
        writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work).GetAwaiter().GetResult();

    /// <summary>「一律顯示來自這個寄件者的遠端內容」在設定檔中的樣子。</summary>
    public static string AllowedSenderInSettings(string profileDirectory)
    {
        string settings = Path.Combine(profileDirectory, "settings.json");
        return File.Exists(settings) ? File.ReadAllText(settings) : string.Empty;
    }

    /// <summary>把一個設定檔目錄的內容複製到另一個：用來模擬「重新啟動」而保留設定與郵件。</summary>
    public static void CopyProfile(string from, string to)
    {
        foreach (string directory in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(directory.Replace(from, to, StringComparison.Ordinal));
        }

        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            // 記錄檔與行程還鎖著的檔案不必複製
            if (file.Contains(Path.DirectorySeparatorChar + "logs" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                File.Copy(file, file.Replace(from, to, StringComparison.Ordinal), overwrite: true);
            }
            catch (IOException)
            {
                // 瀏覽器的使用者資料夾可能還被鎖著；它不影響這個測試
            }
        }
    }

    /// <summary>郵件在資料庫中的識別碼，依收信時間由舊到新。</summary>
    public static IReadOnlyList<long> MessageIds(string profileDirectory)
    {
        using var connection = new SqliteConnection($"Data Source={ProfileLayout.Resolve(profileDirectory).DatabaseFile};Mode=ReadOnly");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM message ORDER BY received_at";
        using SqliteDataReader reader = command.ExecuteReader();
        var ids = new List<long>();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }

        return ids;
    }

}
