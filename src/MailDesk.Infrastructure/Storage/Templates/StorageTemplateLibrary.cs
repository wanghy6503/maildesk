using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Compose.Templates;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Signatures;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Storage.Templates;

/// <summary>
/// 以郵件資料庫實作的範本管理。保存時文件中的 <c>{{名稱}}</c> 轉為範本變數節點；圖片的內容先寫入內容檔案區，
/// 再在寫入交易中記錄。每個寫入是一個互動優先級、來源為本機操作的交易。
/// </summary>
public sealed class StorageTemplateLibrary : ITemplateLibrary
{
    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly ContentStore _content;
    private readonly DraftChangeFeed _drafts;
    private readonly TimeProvider _time;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者。</param>
    /// <param name="content">內容檔案區（圖片）。</param>
    /// <param name="drafts">草稿的變動通知：圖片複製到草稿之後通知撰寫檢視。</param>
    /// <param name="time">建立與修改的時間。</param>
    public StorageTemplateLibrary(IStorageReader reader, IStorageWriter writer, ContentStore content, DraftChangeFeed drafts, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(time);
        _reader = reader;
        _writer = writer;
        _content = content;
        _drafts = drafts;
        _time = time;
    }

    public event EventHandler? Changed;

    public Task<IReadOnlyList<TemplateSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<TemplateSummary>>(
            (connection, transaction) => [.. connection.Query<(long Id, string Name, string Subject)>(
                    "SELECT id, name, subject FROM template ORDER BY name COLLATE NOCASE, id",
                    transaction: transaction)
                .Select(row => new TemplateSummary(new TemplateId(row.Id), row.Name, row.Subject))],
            cancellationToken);

    public Task<TemplateDetails?> GetAsync(TemplateId id, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync((connection, transaction) => Read(connection, transaction, id), cancellationToken);

    public async Task<TemplateId> CreateAsync(TemplateEdit edit, CancellationToken cancellationToken = default)
    {
        (string name, string document) = Check(edit);
        IReadOnlyList<StoredComposeImage> images = await ComposeAssetStore.WriteContentAsync(_content, edit.NewImages, cancellationToken).ConfigureAwait(false);
        TemplateId id = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
                long created = t.Int64(
                    """
                    INSERT INTO template (name, subject, document, html, text, created_at, updated_at)
                    VALUES (@name, @subject, @document, @html, @text, @now, @now) RETURNING id
                    """,
                    ("@name", name),
                    ("@subject", (edit.Subject ?? string.Empty).Trim()),
                    ("@document", document),
                    ("@html", edit.Html),
                    ("@text", edit.Text),
                    ("@now", now));
                ComposeAssetStore.Save(t, ComposeAssetOwnerKind.Template, created, edit.Html, document, images);
                return new TemplateId(created);
            },
            cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return id;
    }

    public async Task<bool> UpdateAsync(TemplateId id, TemplateEdit edit, CancellationToken cancellationToken = default)
    {
        (string name, string document) = Check(edit);
        IReadOnlyList<StoredComposeImage> images = await ComposeAssetStore.WriteContentAsync(_content, edit.NewImages, cancellationToken).ConfigureAwait(false);
        bool updated = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                int rows = t.Execute(
                    """
                    UPDATE template SET name = @name, subject = @subject, document = @document, html = @html, text = @text, updated_at = @now
                    WHERE id = @id
                    """,
                    ("@name", name),
                    ("@subject", (edit.Subject ?? string.Empty).Trim()),
                    ("@document", document),
                    ("@html", edit.Html),
                    ("@text", edit.Text),
                    ("@now", _time.GetUtcNow().ToUnixTimeMilliseconds()),
                    ("@id", id.Value));
                if (rows == 0)
                {
                    return false;
                }

                ComposeAssetStore.Save(t, ComposeAssetOwnerKind.Template, id.Value, edit.Html, document, images);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (updated)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return updated;
    }

    public async Task<bool> DeleteAsync(TemplateId id, CancellationToken cancellationToken = default)
    {
        // 圖片由資料庫串聯刪除
        bool deleted = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Execute("DELETE FROM template WHERE id = @id", ("@id", id.Value)) > 0,
            cancellationToken).ConfigureAwait(false);
        if (deleted)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return deleted;
    }

    public Task<byte[]?> ReadImageAsync(long image, CancellationToken cancellationToken = default) =>
        ComposeAssetStore.ReadContentAsync(_reader, _content, image, cancellationToken);

    public async Task<ComposeImageCopyResult> CopyImagesToDraftAsync(TemplateId id, DraftId draft, CancellationToken cancellationToken = default)
    {
        (ComposeImageCopyResult result, IReadOnlyDictionary<DraftId, DraftChangeKinds> changes) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => (ComposeAssetStore.CopyToDraft(t, ComposeAssetOwnerKind.Template, id.Value, draft, userAction: true), DraftStore.Changes(t).Snapshot()),
            cancellationToken).ConfigureAwait(false);
        _drafts.Publish(changes);
        return result;
    }

    private static TemplateDetails? Read(SqliteConnection connection, SqliteTransaction transaction, TemplateId id)
    {
        List<(long Id, string Name, string Subject, string Document, string Html, string Text)> rows = connection.Query<(long, string, string, string, string, string)>(
            "SELECT id, name, subject, document, html, text FROM template WHERE id = @id",
            new { id = id.Value },
            transaction).AsList();
        if (rows.Count == 0)
        {
            return null;
        }

        (long key, string name, string subject, string document, string html, string text) = rows[0];
        return new TemplateDetails(new TemplateId(key), name, subject, document, html, text, ComposeAssetStore.Images(connection, transaction, ComposeAssetOwnerKind.Template, key));
    }

    private static (string Name, string Document) Check(TemplateEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(edit.Document);
        ArgumentNullException.ThrowIfNull(edit.Html);
        ArgumentNullException.ThrowIfNull(edit.Text);
        string name = (edit.Name ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new ArgumentException("A template needs a name.", nameof(edit));
        }

        return (name, TemplateDocument.ParseVariables(edit.Document));
    }
}

/// <summary>範本管理的相依注入註冊。</summary>
public static class TemplateLibraryServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ITemplateLibrary"/>（單一實例）與簽名、範本圖片的內容參照來源（不可回收）。
    /// 需要容器中已有郵件儲存、內容檔案區與草稿儲存（<c>AddDraftStorage</c>）的註冊。
    /// </summary>
    public static IServiceCollection AddTemplateLibrary(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITemplateLibrary>(provider => new StorageTemplateLibrary(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<DraftChangeFeed>(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IContentReferenceSource, ComposeAssetContentSource>());
        return services;
    }
}
