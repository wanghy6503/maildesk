using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Storage.Signatures;

/// <summary>
/// 以郵件資料庫實作的簽名管理，同時是撰寫檢視切換身分時的簽名來源。圖片的內容先寫入內容檔案區，再在寫入交易中記錄；
/// 交易失敗留下的內容檔案由清理回收。每個寫入是一個互動優先級、來源為本機操作的交易。
/// </summary>
public sealed class StorageSignatureLibrary : ISignatureLibrary, ISignatureSource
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
    public StorageSignatureLibrary(IStorageReader reader, IStorageWriter writer, ContentStore content, DraftChangeFeed drafts, TimeProvider time)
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

    public Task<IReadOnlyList<SignatureSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<SignatureSummary>>(
            (connection, transaction) => [.. connection.Query<(long Id, string Name)>(
                    "SELECT id, name FROM signature ORDER BY name COLLATE NOCASE, id",
                    transaction: transaction)
                .Select(row => new SignatureSummary(new SignatureId(row.Id), row.Name))],
            cancellationToken);

    public Task<SignatureDetails?> GetAsync(SignatureId signature, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync((connection, transaction) => Read(connection, transaction, signature), cancellationToken);

    async Task<SignatureContent?> ISignatureSource.GetAsync(SignatureId signature, CancellationToken cancellationToken) =>
        await GetAsync(signature, cancellationToken).ConfigureAwait(false) is { } details
            ? new SignatureContent(details.Id, details.Html, details.Text)
            : null;

    public async Task<SignatureId> CreateAsync(SignatureEdit edit, CancellationToken cancellationToken = default)
    {
        string name = CheckName(edit);
        IReadOnlyList<StoredComposeImage> images = await ComposeAssetStore.WriteContentAsync(_content, edit.NewImages, cancellationToken).ConfigureAwait(false);
        SignatureId id = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
                long created = t.Int64(
                    """
                    INSERT INTO signature (name, document, html, text, created_at, updated_at)
                    VALUES (@name, @document, @html, @text, @now, @now) RETURNING id
                    """,
                    ("@name", name),
                    ("@document", edit.Document),
                    ("@html", edit.Html),
                    ("@text", edit.Text),
                    ("@now", now));
                ComposeAssetStore.Save(t, ComposeAssetOwnerKind.Signature, created, edit.Html, edit.Document, images);
                return new SignatureId(created);
            },
            cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return id;
    }

    public async Task<bool> UpdateAsync(SignatureId signature, SignatureEdit edit, CancellationToken cancellationToken = default)
    {
        string name = CheckName(edit);
        IReadOnlyList<StoredComposeImage> images = await ComposeAssetStore.WriteContentAsync(_content, edit.NewImages, cancellationToken).ConfigureAwait(false);
        bool updated = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                int rows = t.Execute(
                    "UPDATE signature SET name = @name, document = @document, html = @html, text = @text, updated_at = @now WHERE id = @id",
                    ("@name", name),
                    ("@document", edit.Document),
                    ("@html", edit.Html),
                    ("@text", edit.Text),
                    ("@now", _time.GetUtcNow().ToUnixTimeMilliseconds()),
                    ("@id", signature.Value));
                if (rows == 0)
                {
                    return false;
                }

                ComposeAssetStore.Save(t, ComposeAssetOwnerKind.Signature, signature.Value, edit.Html, edit.Document, images);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (updated)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return updated;
    }

    public async Task<bool> DeleteAsync(SignatureId signature, CancellationToken cancellationToken = default)
    {
        // 以它為預設的身分由資料庫改為沒有預設簽名，它的圖片由資料庫串聯刪除；草稿中已插入的簽名內容不變
        bool deleted = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Execute("DELETE FROM signature WHERE id = @id", ("@id", signature.Value)) > 0,
            cancellationToken).ConfigureAwait(false);
        if (deleted)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return deleted;
    }

    public Task<byte[]?> ReadImageAsync(long image, CancellationToken cancellationToken = default) =>
        ComposeAssetStore.ReadContentAsync(_reader, _content, image, cancellationToken);

    public async Task<ComposeImageCopyResult> CopyImagesToDraftAsync(SignatureId signature, DraftId draft, CancellationToken cancellationToken = default)
    {
        (ComposeImageCopyResult result, IReadOnlyDictionary<DraftId, DraftChangeKinds> changes) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => (ComposeAssetStore.CopyToDraft(t, ComposeAssetOwnerKind.Signature, signature.Value, draft, userAction: false), DraftStore.Changes(t).Snapshot()),
            cancellationToken).ConfigureAwait(false);
        _drafts.Publish(changes);
        return result;
    }

    private static SignatureDetails? Read(SqliteConnection connection, SqliteTransaction transaction, SignatureId signature)
    {
        List<(long Id, string Name, string Document, string Html, string Text)> rows = connection.Query<(long, string, string, string, string)>(
            "SELECT id, name, document, html, text FROM signature WHERE id = @id",
            new { id = signature.Value },
            transaction).AsList();
        if (rows.Count == 0)
        {
            return null;
        }

        (long id, string name, string document, string html, string text) = rows[0];
        return new SignatureDetails(new SignatureId(id), name, document, html, text, ComposeAssetStore.Images(connection, transaction, ComposeAssetOwnerKind.Signature, id));
    }

    private static string CheckName(SignatureEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(edit.Document);
        ArgumentNullException.ThrowIfNull(edit.Html);
        ArgumentNullException.ThrowIfNull(edit.Text);
        string name = (edit.Name ?? string.Empty).Trim();
        return name.Length > 0 ? name : throw new ArgumentException("A signature needs a name.", nameof(edit));
    }
}

/// <summary>簽名管理的相依注入註冊。</summary>
public static class SignatureLibraryServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="StorageSignatureLibrary"/> 為 <see cref="ISignatureLibrary"/> 與 <see cref="ISignatureSource"/>（同一個單一實例），
    /// 以及簽名與範本圖片的內容參照來源（不可回收）。需要容器中已有郵件儲存、內容檔案區與草稿儲存（<c>AddDraftStorage</c>）的註冊。
    /// </summary>
    public static IServiceCollection AddSignatureLibrary(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new StorageSignatureLibrary(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<DraftChangeFeed>(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<ISignatureLibrary>(provider => provider.GetRequiredService<StorageSignatureLibrary>());
        services.TryAddSingleton<ISignatureSource>(provider => provider.GetRequiredService<StorageSignatureLibrary>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IContentReferenceSource, ComposeAssetContentSource>());
        return services;
    }
}
