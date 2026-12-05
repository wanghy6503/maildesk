using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Compose.Templates;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Signatures;

/// <summary>簽名與範本的內嵌圖片屬於誰。</summary>
public enum ComposeAssetOwnerKind
{
    Signature,
    Template,
}

/// <summary>一張已寫入內容檔案區、準備在保存時加入的新圖片。</summary>
/// <param name="ContentId">Content-ID（不含角括號）。</param>
/// <param name="FileName">檔名。</param>
/// <param name="ContentType">MIME 類型。</param>
/// <param name="Content">內容檔案。</param>
public sealed record StoredComposeImage(string ContentId, string FileName, string ContentType, StoredContent Content);

/// <summary>
/// 簽名與範本的內嵌圖片（<c>compose_asset</c>）的讀寫，以及把它們複製成草稿的內嵌附件。寫入的方法都在呼叫端的寫入交易中同步執行。
/// </summary>
public static class ComposeAssetStore
{
    /// <summary>撰寫中一份草稿的附件與內嵌圖片的總和上限，與草稿儲存相同。</summary>
    public const long MaxDraftBytes = DraftStore.MaxAttachmentBytes;

    /// <summary>擁有者的所有圖片，依加入的順序。</summary>
    public static IReadOnlyList<ComposeImage> Images(SqliteConnection connection, SqliteTransaction transaction, ComposeAssetOwnerKind kind, long owner)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return [.. connection.Query<(long Id, string ContentId, string FileName, string ContentType, long Size)>(
                $"SELECT id, content_id, file_name, content_type, size FROM compose_asset WHERE {Column(kind)} = @owner ORDER BY id",
                new { owner },
                transaction)
            .Select(row => new ComposeImage(row.Id, row.ContentId, row.FileName, row.ContentType, row.Size))];
    }

    /// <summary>一張圖片的內容雜湊；不存在時為 <see langword="null"/>。</summary>
    public static string? ContentHashOf(SqliteConnection connection, SqliteTransaction transaction, long image)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.QuerySingleOrDefault<string?>("SELECT content_hash FROM compose_asset WHERE id = @image", new { image }, transaction);
    }

    /// <summary>
    /// 保存擁有者的圖片：加入這次的新圖片（擁有者已有相同 Content-ID 的不重複加入），再刪除 HTML 與文件都不再參照的圖片。
    /// 刪除的圖片的內容檔案不再被參照，由內容檔案區的清理回收。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="kind">擁有者的種類。</param>
    /// <param name="owner">擁有者的識別碼。</param>
    /// <param name="html">保存的 HTML（以 <c>cid:</c> 參照圖片）。</param>
    /// <param name="document">保存的文件模型（圖片節點以 <c>cid</c> 參照圖片）。</param>
    /// <param name="added">這次的新圖片。</param>
    public static void Save(IWriteTransaction transaction, ComposeAssetOwnerKind kind, long owner, string html, string document, IReadOnlyList<StoredComposeImage> added)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(added);
        HashSet<string> referenced = new(DraftDerivation.ReferencedContentIds(html), StringComparer.OrdinalIgnoreCase);
        referenced.UnionWith(TemplateDocument.ImageContentIds(document));
        string column = Column(kind);
        foreach (StoredComposeImage image in added.Where(image => referenced.Contains(image.ContentId)))
        {
            if (transaction.Int64OrNull(
                    $"SELECT id FROM compose_asset WHERE {column} = @owner AND content_id = @cid",
                    ("@owner", owner),
                    ("@cid", image.ContentId)) is not null)
            {
                continue;
            }

            transaction.Execute(
                $"""
                INSERT INTO compose_asset ({column}, content_id, file_name, content_type, size, content_hash)
                VALUES (@owner, @cid, @name, @type, @size, @hash)
                """,
                ("@owner", owner),
                ("@cid", image.ContentId),
                ("@name", image.FileName),
                ("@type", image.ContentType),
                ("@size", image.Content.Length),
                ("@hash", image.Content.Hash.Value));
        }

        foreach ((long id, string contentId) in transaction.Query(
            $"SELECT id, content_id FROM compose_asset WHERE {column} = @owner",
            r => (r.GetInt64(0), r.GetString(1)),
            ("@owner", owner)))
        {
            if (!referenced.Contains(contentId))
            {
                transaction.Execute("DELETE FROM compose_asset WHERE id = @id", ("@id", id));
            }
        }
    }

    /// <summary>
    /// 把擁有者的圖片複製成草稿的內嵌附件（就緒、Content-ID 不變、來源是簽名或範本的圖片）。草稿已有相同 Content-ID 的內嵌附件時略過；
    /// 加入會讓附件與內嵌圖片的總和超過上限的圖片不加入。草稿不存在或不是編輯中時什麼都不做。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="kind">擁有者的種類。</param>
    /// <param name="owner">擁有者的識別碼。</param>
    /// <param name="draft">草稿。</param>
    /// <param name="userAction">這是使用者的修改（草稿因此不再是未修改）。</param>
    public static ComposeImageCopyResult CopyToDraft(IWriteTransaction transaction, ComposeAssetOwnerKind kind, long owner, DraftId draft, bool userAction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (transaction.Int64OrNull("SELECT id FROM draft WHERE id = @id AND state = 'editing'", ("@id", draft.Value)) is null)
        {
            return ComposeImageCopyResult.NotEditable;
        }

        List<(string ContentId, string FileName, string ContentType, long Size, string Hash)> images = transaction.Query(
            $"SELECT content_id, file_name, content_type, size, content_hash FROM compose_asset WHERE {Column(kind)} = @owner ORDER BY id",
            r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4)),
            ("@owner", owner));
        int copied = 0;
        int tooLarge = 0;
        foreach ((string contentId, string fileName, string contentType, long size, string hash) in images)
        {
            if (transaction.Int64OrNull(
                    "SELECT id FROM draft_attachment WHERE draft_id = @draft AND content_id = @cid AND state IN ('adding', 'ready')",
                    ("@draft", draft.Value),
                    ("@cid", contentId)) is not null)
            {
                continue;
            }

            if (DraftStore.AttachmentBytes(transaction, draft) + size > MaxDraftBytes)
            {
                tooLarge++;
                continue;
            }

            DraftStore.AddAttachment(
                transaction,
                draft,
                new NewDraftAttachment(fileName, contentType, DraftAttachmentSource.Asset) { Size = size, ContentHash = hash, ContentId = contentId },
                userAction);
            copied++;
        }

        return new ComposeImageCopyResult(copied, tooLarge, DraftEditable: true);
    }

    /// <summary>
    /// 簽名的圖片作為新草稿的內嵌附件（就緒、Content-ID 不變）：建立草稿時插入身分的預設簽名，它的圖片隨草稿一起寫入。
    /// </summary>
    public static IReadOnlyList<NewDraftAttachment> SignatureAttachments(SqliteConnection connection, SqliteTransaction transaction, SignatureId signature)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return [.. connection.Query<(string ContentId, string FileName, string ContentType, long Size, string Hash)>(
                "SELECT content_id, file_name, content_type, size, content_hash FROM compose_asset WHERE signature_id = @signature ORDER BY id",
                new { signature = signature.Value },
                transaction)
            .Select(row => new NewDraftAttachment(row.FileName, row.ContentType, DraftAttachmentSource.Asset)
            {
                Size = row.Size,
                ContentHash = row.Hash,
                ContentId = row.ContentId,
            })];
    }

    /// <summary>以 <see cref="StoredComposeImage"/> 寫入這次的新圖片的內容（在交易之外、保存之前）。</summary>
    public static async Task<IReadOnlyList<StoredComposeImage>> WriteContentAsync(ContentStore content, IReadOnlyList<ComposeImageInput> images, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(images);
        var stored = new List<StoredComposeImage>(images.Count);
        foreach (ComposeImageInput image in images)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(image.ContentId);
            StoredContent written = await content.WriteAsync(image.Content, cancellationToken).ConfigureAwait(false);
            stored.Add(new StoredComposeImage(image.ContentId.Trim('<', '>'), string.IsNullOrWhiteSpace(image.FileName) ? "image" : image.FileName, image.ContentType, written));
        }

        return stored;
    }

    /// <summary>讀出一張圖片的內容；不存在或內容檔案遺失時為 <see langword="null"/>。</summary>
    public static async Task<byte[]?> ReadContentAsync(IStorageReader reader, ContentStore content, long image, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(content);
        string? hash = await reader.ReadAsync((connection, transaction) => ContentHashOf(connection, transaction, image), cancellationToken).ConfigureAwait(false);
        if (hash is null || !ContentHash.TryParse(hash, out ContentHash parsed) || !content.TryOpenRead(parsed, out Stream? stream))
        {
            return null;
        }

        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            return buffer.ToArray();
        }
    }

    private static string Column(ComposeAssetOwnerKind kind) => kind == ComposeAssetOwnerKind.Signature ? "signature_id" : "template_id";
}

/// <summary>簽名與範本的內嵌圖片的內容：使用者的資料，不可回收；圖片刪除（或擁有者刪除）之後才由內容檔案區的清理回收。</summary>
public sealed class ComposeAssetContentSource : IContentReferenceSource
{
    public bool IsEvictable => false;

    public IEnumerable<string> ReadReferencedHashes(SqliteConnection connection, SqliteTransaction transaction) =>
        connection.Query<string>("SELECT DISTINCT content_hash FROM compose_asset", transaction: transaction).AsList();
}
