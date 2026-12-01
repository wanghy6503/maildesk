using MailDesk.PerfLab.Corpus;
using Microsoft.Data.Sqlite;

namespace MailDesk.PerfLab.Storage;

[Flags]
internal enum SearchIndexes
{
    None = 0,
    Trigram = 1,
    Unigram = 2,
    LatinTrigram = 4,
}

/// <summary>
/// 以單一寫入連線新增、修改、刪除郵件，並同步維護指定的全文索引。
/// trigram 是外部內容索引，刪除舊內容時必須提供原本被索引的文字，因此修改與刪除前要先讀出舊值；
/// unigram 與非中日韓 trigram 是可刪除的無內容索引，直接以 rowid 刪除或整列更新，寫入前由程式轉換文字。
/// </summary>
internal sealed class MessageWriter : IDisposable
{
    private readonly SearchIndexes _indexes;
    private readonly SqliteCommand _begin;
    private readonly SqliteCommand _commit;
    private readonly SqliteCommand _insertMessage;
    private readonly SqliteCommand _insertText;
    private readonly SqliteCommand _selectText;
    private readonly SqliteCommand _updateBody;
    private readonly SqliteCommand _deleteMessage;
    private readonly SqliteCommand _insertTrigram;
    private readonly SqliteCommand _deleteTrigram;
    private readonly List<ContentlessIndex> _contentless = [];

    public MessageWriter(SqliteConnection connection, SearchIndexes indexes)
    {
        _indexes = indexes;
        // 寫入者一開始就取得寫入鎖，避免交易中途由讀鎖升級失敗
        _begin = Db.Command(connection, "BEGIN IMMEDIATE");
        _commit = Db.Command(connection, "COMMIT");
        _insertMessage = Db.Command(connection,
            "INSERT INTO messages(id, account_id, folder_id, received_at, is_read, subject, sender) VALUES($id, $account, $folder, $at, $read, $subject, $sender)");
        _insertText = Db.Command(connection,
            "INSERT INTO message_text(id, subject, sender, recipients, body) VALUES($id, $subject, $sender, $recipients, $body)");
        _selectText = Db.Command(connection, "SELECT subject, sender, recipients, body FROM message_text WHERE id = $id");
        _updateBody = Db.Command(connection, "UPDATE message_text SET body = $body WHERE id = $id");
        _deleteMessage = Db.Command(connection, "DELETE FROM messages WHERE id = $id");
        _insertTrigram = Db.Command(connection,
            "INSERT INTO fts_tri(rowid, subject, sender, recipients, body) VALUES($id, $subject, $sender, $recipients, $body)");
        _deleteTrigram = Db.Command(connection,
            "INSERT INTO fts_tri(fts_tri, rowid, subject, sender, recipients, body) VALUES('delete', $id, $subject, $sender, $recipients, $body)");
        if (indexes.HasFlag(SearchIndexes.Unigram))
        {
            _contentless.Add(new ContentlessIndex(connection, "fts_uni", SearchSchema.Segment));
        }

        if (indexes.HasFlag(SearchIndexes.LatinTrigram))
        {
            _contentless.Add(new ContentlessIndex(connection, "fts_latin", SearchSchema.LatinText));
        }
    }

    public void Begin() => _begin.ExecuteNonQuery();

    public void Commit() => _commit.ExecuteNonQuery();

    public void Insert(MailMessage message)
    {
        Run(_insertMessage, ("$id", message.Id), ("$account", message.AccountId), ("$folder", message.FolderId),
            ("$at", message.ReceivedAt), ("$read", message.IsRead ? 1 : 0), ("$subject", message.Subject), ("$sender", message.Sender));
        var text = new IndexedText(message.Subject, message.Sender, message.Recipients, message.Body);
        RunText(_insertText, message.Id, text);
        if (_indexes.HasFlag(SearchIndexes.Trigram))
        {
            RunText(_insertTrigram, message.Id, text);
        }

        foreach (ContentlessIndex index in _contentless)
        {
            RunText(index.Insert, message.Id, text.Transform(index.Transform));
        }
    }

    public void UpdateBody(long id, string body)
    {
        IndexedText old = Read(id);
        IndexedText updated = old with { Body = body };
        if (_indexes.HasFlag(SearchIndexes.Trigram))
        {
            RunText(_deleteTrigram, id, old);
        }

        Run(_updateBody, ("$id", id), ("$body", body));
        if (_indexes.HasFlag(SearchIndexes.Trigram))
        {
            RunText(_insertTrigram, id, updated);
        }

        foreach (ContentlessIndex index in _contentless)
        {
            RunText(index.Update, id, updated.Transform(index.Transform));
        }
    }

    public void Delete(long id)
    {
        if (_indexes.HasFlag(SearchIndexes.Trigram))
        {
            RunText(_deleteTrigram, id, Read(id));
        }

        foreach (ContentlessIndex index in _contentless)
        {
            Run(index.Delete, ("$id", id));
        }

        // message_text 隨外鍵串聯刪除
        Run(_deleteMessage, ("$id", id));
    }

    public void Dispose()
    {
        foreach (SqliteCommand command in new[]
        {
            _begin, _commit, _insertMessage, _insertText, _selectText, _updateBody, _deleteMessage, _insertTrigram, _deleteTrigram,
        }.Concat(_contentless.SelectMany(i => new[] { i.Insert, i.Update, i.Delete })))
        {
            command.Dispose();
        }
    }

    private IndexedText Read(long id)
    {
        _selectText.Parameters.Clear();
        _selectText.Parameters.AddWithValue("$id", id);
        using SqliteDataReader reader = _selectText.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException($"Message {id} does not exist.");
        }

        return new IndexedText(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
    }

    private static void RunText(SqliteCommand command, long id, IndexedText text) =>
        Run(command, ("$id", id), ("$subject", text.Subject), ("$sender", text.Sender), ("$recipients", text.Recipients), ("$body", text.Body));

    private static void Run(SqliteCommand command, params (string Name, object Value)[] parameters)
    {
        command.Parameters.Clear();
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    private sealed record IndexedText(string Subject, string Sender, string Recipients, string Body)
    {
        public IndexedText Transform(Func<string, string> transform) => new(transform(Subject), transform(Sender), transform(Recipients), transform(Body));
    }

    private sealed class ContentlessIndex(SqliteConnection connection, string table, Func<string, string> transform)
    {
        public Func<string, string> Transform { get; } = transform;

        public SqliteCommand Insert { get; } = Db.Command(connection,
            $"INSERT INTO {table}(rowid, subject, sender, recipients, body) VALUES($id, $subject, $sender, $recipients, $body)");

        public SqliteCommand Update { get; } = Db.Command(connection,
            $"UPDATE {table} SET subject = $subject, sender = $sender, recipients = $recipients, body = $body WHERE rowid = $id");

        public SqliteCommand Delete { get; } = Db.Command(connection, $"DELETE FROM {table} WHERE rowid = $id");
    }
}
