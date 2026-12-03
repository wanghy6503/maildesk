using System.Text.Json;
using System.Text.RegularExpressions;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.SyntheticMail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.SyntheticMail;

/// <summary>合成資料集：經由產品的寫入路徑寫出一致的資料，形狀涵蓋同步會遇到的情形，配置與設定檔相同。</summary>
public sealed partial class SyntheticMailGeneratorTests(SyntheticDataset dataset) : IClassFixture<SyntheticDataset>
{
    private SyntheticMailResult Result => dataset.Result;

    [Fact]
    public void Generated_profile_matches_the_from_scratch_computation_and_the_requested_counts()
    {
        Assert.Equal(1_500, Result.Messages);
        Assert.Equal(3, Result.Accounts);
        Assert.Equal((int)Math.Ceiling(1_500 / 50d), Result.TransactionMilliseconds.Count);
        SyntheticProfile.AssertConsistent(Result);
    }

    [Fact]
    public void Database_and_content_files_are_where_the_profile_layout_puts_them()
    {
        Assert.True(File.Exists(Result.Profile.DatabaseFile));
        // 寫入者關閉時已把 WAL 寫回資料庫；其他測試的唯讀連線可能留下空的 WAL 檔
        var wal = new FileInfo(Result.Profile.DatabaseFile + "-wal");
        Assert.True(!wal.Exists || wal.Length == 0, "every committed page is in the database file");
        Assert.False(Directory.Exists(Path.Combine(Result.Profile.ContentDirectory, "tmp")) && Directory.EnumerateFiles(Path.Combine(Result.Profile.ContentDirectory, "tmp")).Any());

        using SqliteConnection connection = SyntheticProfile.Open(Result);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT content_hash, size FROM message_part WHERE content_hash IS NOT NULL";
        using SqliteDataReader reader = command.ExecuteReader();
        int files = 0;
        while (reader.Read())
        {
            string hash = reader.GetString(0);
            var file = new FileInfo(Path.Combine(Result.Profile.ContentDirectory, hash[..2], hash));
            Assert.True(file.Exists, $"content file {hash} is missing");
            Assert.Equal(reader.GetInt64(1), file.Length);
            files++;
        }

        Assert.Equal(Result.ContentFiles, files);
    }

    [Fact]
    public void Accounts_have_complete_role_folders_nested_folders_and_labels()
    {
        using SqliteConnection connection = SyntheticProfile.Open(Result);
        Assert.Equal(1, SyntheticProfile.Scalar(connection, "SELECT count(*) FROM account WHERE uses_labels = 1 AND provider = 'gmail'"));
        Assert.Equal(2, SyntheticProfile.Scalar(connection, "SELECT count(*) FROM account WHERE uses_labels = 0 AND provider = 'imap'"));
        foreach (string role in (string[])["inbox", "sent", "drafts", "junk", "trash", "starred", "all_mail"])
        {
            Assert.Equal(3, SyntheticProfile.Scalar(connection, $"SELECT count(DISTINCT account_id) FROM folder WHERE role = '{role}'"));
        }

        Assert.Equal(1, SyntheticProfile.Scalar(connection, "SELECT count(*) FROM folder WHERE role = 'all'"));
        Assert.Equal(2, SyntheticProfile.Scalar(connection, "SELECT count(*) FROM folder WHERE role = 'archive'"));
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM folder WHERE kind = 'label' AND role = 'general'") >= 5);

        // 巢狀：路徑中有兩個分隔字元
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM folder WHERE kind = 'label' AND path LIKE '%/%/%'") > 0);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM folder WHERE kind = 'folder' AND delimiter = '/' AND path LIKE '%/%/%'") > 0);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM folder WHERE kind = 'folder' AND delimiter = '.' AND path LIKE '%.%.%'") > 0);
    }

    [Fact]
    public void Thread_lengths_have_a_long_tail()
    {
        using SqliteConnection connection = SyntheticProfile.Open(Result);
        List<long> lengths = SyntheticProfile.Column<long>(connection, "SELECT count(*) FROM message GROUP BY thread_id");
        double shortShare = lengths.Count(l => l <= 3) / (double)lengths.Count;
        Assert.True(shortShare is > 0.75 and < 0.95, $"share of threads with one to three messages: {shortShare:P1}");
        Assert.True(lengths.Max() >= 16, $"longest thread has {lengths.Max()} messages");
    }

    [Fact]
    public void Replies_reply_alls_and_forwards_carry_reference_chains()
    {
        using SqliteConnection connection = SyntheticProfile.Open(Result);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM message WHERE subject LIKE 'RE: %' OR subject LIKE 'Re: %'") > 100);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM message WHERE subject LIKE 'FW: %' AND in_reply_to IS NOT NULL") > 10);

        // 全部回覆：回覆的郵件同時有副本收件者
        Assert.True(SyntheticProfile.Scalar(connection,
            "SELECT count(*) FROM message WHERE in_reply_to IS NOT NULL AND json_array_length(addresses, '$.cc') > 0") > 10);

        // 長討論串的 References 帶著整條鏈，最後一個值就是 In-Reply-To
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM message WHERE json_array_length(reference_ids) >= 10") > 0);
        Assert.Equal(0, SyntheticProfile.Scalar(connection,
            "SELECT count(*) FROM message WHERE in_reply_to IS NOT NULL AND reference_ids ->> '$[#-1]' IS NOT in_reply_to"));

        // 有些回覆的對象不是討論串中的上一封，形成分支：同一封郵件被回覆兩次以上
        Assert.True(SyntheticProfile.Scalar(connection,
            "SELECT count(*) FROM (SELECT in_reply_to FROM message WHERE in_reply_to IS NOT NULL GROUP BY account_id, in_reply_to HAVING count(*) >= 2)") > 0);
    }

    [Fact]
    public void Copies_and_flags_cover_self_addressed_labels_stars_unread_drafts_trash_and_junk()
    {
        using SqliteConnection connection = SyntheticProfile.Open(Result);

        // 寄給自己：同一封郵件在同一個資料夾有兩份副本
        Assert.True(SyntheticProfile.Scalar(connection,
            "SELECT count(*) FROM (SELECT message_id FROM placement GROUP BY message_id, folder_id HAVING count(*) = 2)") > 0);

        // 使用標籤的帳號：郵件帶有兩個以上的標籤
        Assert.True(SyntheticProfile.Scalar(connection,
            "SELECT count(*) FROM (SELECT message_id FROM message_label GROUP BY message_id HAVING count(*) >= 2)") > 0);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM message WHERE is_starred = 1") > 10);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM message WHERE is_unread = 1") > 10);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM message WHERE is_draft = 1") > 0);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM thread_folder f JOIN folder c ON c.id = f.folder_id WHERE c.role = 'drafts'") > 0);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM placement p JOIN folder f ON f.id = p.folder_id WHERE f.role = 'trash'") > 0);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM placement p JOIN folder f ON f.id = p.folder_id WHERE f.role = 'junk'") > 0);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM placement WHERE flags & 8 = 8") > 0, "answered");
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM placement WHERE flags & 16 = 16") > 0, "forwarded");
    }

    [Fact]
    public void Subjects_and_bodies_mix_chinese_and_english_with_long_html_and_attachment_metadata()
    {
        using SqliteConnection connection = SyntheticProfile.Open(Result);
        List<string> subjects = SyntheticProfile.Column<string>(connection, "SELECT subject FROM message");
        double chinese = subjects.Count(s => Cjk().IsMatch(s)) / (double)subjects.Count;
        Assert.True(chinese is > 0.4 and < 0.9, $"share of Chinese subjects: {chinese:P1}");

        Assert.True(SyntheticProfile.Scalar(connection,
            "SELECT count(*) FROM message_part WHERE content_type = 'text/html' AND content_hash IS NOT NULL AND size >= 20000") > 10);
        Assert.True(SyntheticProfile.Scalar(connection,
            "SELECT count(*) FROM message_part WHERE role = 'attachment' AND file_name IS NOT NULL AND content_hash IS NULL") > 50);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM message_part WHERE role = 'inline' AND content_id IS NOT NULL") > 0);
        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM thread WHERE has_attachments = 1") > 50);

        // 內文真的在內容檔案區；HTML 的內文引用內嵌圖片的 Content-ID
        string html = File.ReadAllText(ContentPath(connection,
            "SELECT p.content_hash FROM message_part p JOIN message_part i ON i.message_id = p.message_id AND i.role = 'inline' "
            + "WHERE p.content_type = 'text/html' AND p.content_hash IS NOT NULL LIMIT 1"));
        Assert.Contains("cid:", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Most_bodies_are_downloaded_with_snippets_and_some_old_messages_have_only_headers()
    {
        using SqliteConnection connection = SyntheticProfile.Open(Result);
        long total = SyntheticProfile.Scalar(connection, "SELECT count(*) FROM message");
        long downloaded = SyntheticProfile.Scalar(connection, "SELECT count(*) FROM message WHERE download_state = 1 AND snippet IS NOT NULL");
        long headersOnly = SyntheticProfile.Scalar(connection, "SELECT count(*) FROM message WHERE download_state = 0 AND snippet IS NULL");
        Assert.Equal(total, downloaded + headersOnly);
        Assert.InRange(headersOnly, 1, total / 20);

        string plain = File.ReadAllText(ContentPath(connection,
            "SELECT content_hash FROM message_part WHERE content_type = 'text/plain' AND content_hash IS NOT NULL LIMIT 1"));
        Assert.False(string.IsNullOrWhiteSpace(plain));
    }

    [Fact]
    public void Received_times_spread_over_three_years_before_the_origin()
    {
        using SqliteConnection connection = SyntheticProfile.Open(Result);
        long origin = SyntheticMailOptions.DefaultOrigin.ToUnixTimeMilliseconds();
        long oldest = SyntheticProfile.Scalar(connection, "SELECT min(received_at) FROM message");
        long newest = SyntheticProfile.Scalar(connection, "SELECT max(received_at) FROM message");
        Assert.True(newest < origin);
        Assert.True(origin - newest < TimeSpan.FromDays(30).TotalMilliseconds, "recent messages exist");
        Assert.InRange(origin - oldest, (long)TimeSpan.FromDays(900).TotalMilliseconds, (long)TimeSpan.FromDays(1096).TotalMilliseconds);

        // 識別碼依收信時間產生，所以依識別碼排序就近似依收信時間排序
        List<long> times = SyntheticProfile.Column<long>(connection, "SELECT received_at FROM message ORDER BY id");
        Assert.Equal([.. times.Order()], times);
    }

    [Fact]
    public void Senders_and_recipients_of_threads_exclude_the_account_address()
    {
        using SqliteConnection connection = SyntheticProfile.Open(Result);
        List<string> own = SyntheticProfile.Column<string>(connection, "SELECT address FROM account");
        foreach (string senders in SyntheticProfile.Column<string>(connection, "SELECT senders FROM thread"))
        {
            using var document = JsonDocument.Parse(senders);
            Assert.DoesNotContain(document.RootElement.EnumerateArray(), e => own.Contains(e.GetProperty("address").GetString()!, StringComparer.OrdinalIgnoreCase));
        }

        Assert.True(SyntheticProfile.Scalar(connection, "SELECT count(*) FROM thread WHERE senders = '[]' AND recipients <> '[]'") > 0,
            "threads with only messages from the account itself list their recipients");
    }

    private string ContentPath(SqliteConnection connection, string sql)
    {
        string hash = SyntheticProfile.Column<string>(connection, sql).First();
        Assert.True(ContentHash.TryParse(hash, out _));
        return Path.Combine(Result.Profile.ContentDirectory, hash[..2], hash);
    }

    [GeneratedRegex(@"\p{IsCJKUnifiedIdeographs}")]
    private static partial Regex Cjk();
}
