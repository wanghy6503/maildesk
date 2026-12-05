using MailDesk.Core.Accounts;
using MailKit;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>個人命名空間：最上層的新資料夾要加上的前綴，以及階層的分隔字元。</summary>
/// <param name="Prefix">前綴（已含分隔字元），例如 <c>INBOX.</c>；沒有前綴時是空字串。</param>
/// <param name="Delimiter">階層的分隔字元；伺服器沒有階層時為 <see langword="null"/>。</param>
public sealed record PersonalNamespace(string Prefix, char? Delimiter);

/// <summary>
/// 資料夾與標籤管理送出的命令：建立、更名、刪除，以及取得單一資料夾的 LIST。
/// </summary>
/// <remarks>
/// <para>
/// 這些命令改變伺服器上的結構，所以不進入操作日誌、也不重試：呼叫端（同步執行者）等待結果並交給使用者。
/// 失敗一律以 <see cref="MailErrorException"/> 擲出。建立時伺服器回應已經存在（<c>[ALREADYEXISTS]</c>）視同成功：
/// 郵件程式庫不把它當成失敗，接著以 LIST 取得那個資料夾；更名時的已經存在則是失敗，診斷碼帶有那個回應碼。
/// </para>
/// <para>
/// 更名與刪除之前，如果這條連線正開著那個資料夾或它的下層，先關閉它（不清除任何郵件），
/// 之後的步驟會重新開啟需要的資料夾。
/// </para>
/// </remarks>
public sealed partial class ImapSession
{
    /// <summary>
    /// 個人命名空間；伺服器沒有回報時以根命名空間與斜線代替。最上層的新資料夾以它的前綴組成完整路徑。
    /// </summary>
    public PersonalNamespace Namespace
    {
        get
        {
            FolderNamespace personal = Personal();
            return new PersonalNamespace(
                personal.Path.Length > 0 ? personal.Path + personal.DirectorySeparator : string.Empty,
                personal.DirectorySeparator == '\0' ? null : personal.DirectorySeparator);
        }
    }

    /// <summary>
    /// 建立一個資料夾（使用標籤的帳號建立的是標籤），並以 LIST 取得伺服器實際的名稱與屬性。
    /// </summary>
    /// <param name="parentPath">上層資料夾的完整路徑；建立在最上層時為 <see langword="null"/>。</param>
    /// <param name="name">名稱的最後一段，不含分隔字元。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>伺服器上的新資料夾。</returns>
    /// <exception cref="MailErrorException">
    /// 無法建立（已經存在不算失敗，傳回那個資料夾）；上層不存在時是
    /// <see cref="MailErrorReason.FolderMissing"/>，沒有權限時是 <see cref="MailErrorReason.AccessBlocked"/>。
    /// </exception>
    /// <exception cref="ArgumentException">名稱是空的。</exception>
    public Task<RemoteFolder> CreateFolderAsync(string? parentPath, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return RunAsync(ImapOperation.Create, ct => CreateCoreAsync(parentPath, name, ct), cancellationToken);
    }

    /// <summary>
    /// 取得單一資料夾（這條連線還不認得它時以 LIST 取得）；伺服器上沒有這個資料夾時為 <see langword="null"/>。
    /// 建立之後，或伺服器以其他方式回應已經存在時，以它確認實際的狀態。
    /// </summary>
    /// <param name="path">完整路徑。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">連線層級的失敗。</exception>
    public Task<RemoteFolder?> FindFolderAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return RunAsync(ImapOperation.List, ct => FindCoreAsync(path, ct), cancellationToken);
    }

    /// <summary>
    /// 改變一個資料夾最後一段的名稱，前面的層級不變。伺服器會一併更名所有下層資料夾。
    /// </summary>
    /// <param name="path">目前的完整路徑。</param>
    /// <param name="name">新的名稱，不含分隔字元。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>更名後的資料夾。</returns>
    /// <exception cref="MailErrorException">
    /// 無法更名；資料夾不存在時是 <see cref="MailErrorReason.FolderMissing"/>，
    /// 目標名稱已經存在時診斷碼帶有 <c>[ALREADYEXISTS]</c>。
    /// </exception>
    /// <exception cref="ArgumentException">名稱是空的。</exception>
    public Task<RemoteFolder> RenameFolderAsync(string path, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return RunAsync(ImapOperation.Rename, ct => RenameCoreAsync(path, name, ct), cancellationToken);
    }

    /// <summary>刪除一個資料夾；其中的郵件也從伺服器上消失。</summary>
    /// <param name="path">完整路徑。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">
    /// 無法刪除；資料夾不存在時是 <see cref="MailErrorReason.FolderMissing"/>，
    /// 伺服器因為還有下層或其他原因拒絕時是 <see cref="MailErrorReason.CommandRejected"/>。
    /// </exception>
    public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return RunAsync(
            ImapOperation.Delete,
            async ct =>
            {
                IMailFolder folder = await _client.GetFolderAsync(path, ct);
                await CloseIfOpenAsync(path, ct);
                await folder.DeleteAsync(ct);
                return true;
            },
            cancellationToken);
    }

    private FolderNamespace Personal() =>
        _client.PersonalNamespaces.Count > 0 ? _client.PersonalNamespaces[0] : new FolderNamespace('/', string.Empty);

    private async Task<RemoteFolder> CreateCoreAsync(string? parentPath, string name, CancellationToken cancellationToken)
    {
        IMailFolder parent = parentPath is null
            ? _client.GetFolder(Personal())
            : await _client.GetFolderAsync(parentPath, cancellationToken);
        IMailFolder? created = await parent.CreateAsync(name, isMessageFolder: true, cancellationToken);
        if (created is null)
        {
            throw new MailErrorException(new MailError(MailErrorReason.UnexpectedResponse, "CREATE without a folder"));
        }

        // 伺服器可能調整名稱或加上屬性（例如自動指定用途），所以以 LIST 取得它實際的樣子
        return await FindCoreAsync(created.FullName, cancellationToken)
            ?? throw new MailErrorException(new MailError(MailErrorReason.UnexpectedResponse, "CREATE folder not listed"));
    }

    private async Task<RemoteFolder> RenameCoreAsync(string path, string name, CancellationToken cancellationToken)
    {
        IMailFolder folder = await _client.GetFolderAsync(path, cancellationToken);
        IMailFolder? parent = folder.ParentFolder ?? _client.GetFolder(Personal());
        await CloseIfOpenAsync(path, cancellationToken);
        await folder.RenameAsync(parent, name, cancellationToken);
        return await FindCoreAsync(folder.FullName, cancellationToken)
            ?? throw new MailErrorException(new MailError(MailErrorReason.UnexpectedResponse, "RENAME folder not listed"));
    }

    private async Task<RemoteFolder?> FindCoreAsync(string path, CancellationToken cancellationToken)
    {
        IMailFolder folder;
        try
        {
            folder = await _client.GetFolderAsync(path, cancellationToken);
        }
        catch (FolderNotFoundException)
        {
            return null;
        }

        return (folder.Attributes & (FolderAttributes.NoSelect | FolderAttributes.NonExistent)) != 0
            ? null
            : Describe(folder, folder.Attributes, Namespace.Prefix);
    }

    /// <summary>
    /// 這條連線正開著這個資料夾或它的下層時先關閉（不清除任何郵件）；更名與刪除都不能在開啟的資料夾上執行。
    /// </summary>
    private async Task CloseIfOpenAsync(string path, CancellationToken cancellationToken)
    {
        IMailFolder? open;
        lock (_lock)
        {
            open = _folder;
        }

        if (open is null || !IsSelfOrDescendant(open.FullName, path, open.DirectorySeparator))
        {
            return;
        }

        await open.CloseAsync(false, cancellationToken);
        lock (_lock)
        {
            Detach(open);
            _folder = null;
            _folderState = null;
            _sequence.Clear();
        }
    }

    private static bool IsSelfOrDescendant(string candidate, string path, char delimiter) =>
        string.Equals(candidate, path, StringComparison.Ordinal)
        || (delimiter != '\0' && candidate.StartsWith(path + delimiter, StringComparison.Ordinal));
}
