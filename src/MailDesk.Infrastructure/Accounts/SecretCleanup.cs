using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Profiles;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Accounts;

/// <summary>機密清理的結果。</summary>
/// <param name="Completed">完成了比對；有任何參照來源讀取失敗時為 <see langword="false"/>，這次沒有刪除任何機密。</param>
/// <param name="DeletedSecrets">刪除的機密數。</param>
/// <param name="FailedDeletions">刪除失敗（檔案被佔用等）的機密數；下一次啟動再試。</param>
public sealed record SecretCleanupResult(bool Completed, int DeletedSecrets, int FailedDeletions);

/// <summary>
/// 刪除沒有任何來源參照的機密檔案：移除帳號、新增帳號或重新授權中途當機時留下的機密。
/// 只考慮建立於本次啟動之前的檔案——本次執行中剛建立的機密可能屬於還沒寫入設定的新增流程；
/// 參照來源（帳號的連線設定、OAuth 用戶端登錄、之後新增的機密種類）以登錄的 <see cref="ISecretReferenceSource"/> 列舉，
/// 任何一個讀取失敗時這次不刪除任何機密，因為少了一個來源，它參照的機密看起來都像是無主的。
/// </summary>
public sealed partial class SecretCleanup
{
    /// <summary>機密檔案與寫入中斷留下的暫存檔的副檔名；兩者都以機密識別碼命名，刪除機密時一併刪除。</summary>
    private static readonly string[] SecretFileExtensions = [".bin", ".tmp"];

    private readonly string _directory;
    private readonly ISecretStore _secrets;
    private readonly IReadOnlyList<ISecretReferenceSource> _sources;
    private readonly ILogger _logger;

    /// <param name="profile">設定檔目錄；機密在其中的 <see cref="ProfileLayout.SecretsDirectory"/>。</param>
    /// <param name="secrets">刪除機密。</param>
    /// <param name="sources">所有參照機密的來源。</param>
    /// <param name="logger">日誌。</param>
    /// <exception cref="ArgumentException">沒有任何來源：那只會是登錄遺漏，不能因此把所有機密當成無主的。</exception>
    public SecretCleanup(ProfileLayout profile, ISecretStore secrets, IEnumerable<ISecretReferenceSource> sources, ILogger<SecretCleanup> logger)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(logger);
        _sources = [.. sources];
        if (_sources.Count == 0)
        {
            throw new ArgumentException("At least one secret reference source is required.", nameof(sources));
        }

        _directory = profile.SecretsDirectory;
        _secrets = secrets;
        _logger = logger;
    }

    /// <summary>刪除建立於 <paramref name="startedAt"/> 之前、而且沒有任何來源參照的機密。</summary>
    /// <param name="startedAt">本次啟動的時間（與檔案系統相同的實際時間）。</param>
    /// <param name="cancellationToken">取消；已刪除的不會復原。</param>
    public async Task<SecretCleanupResult> RunAsync(DateTimeOffset startedAt, CancellationToken cancellationToken = default)
    {
        HashSet<SecretId> candidates = FindCandidates(startedAt.UtcDateTime);
        if (candidates.Count == 0)
        {
            return new SecretCleanupResult(Completed: true, 0, 0);
        }

        var referenced = new HashSet<SecretId>();
        foreach (ISecretReferenceSource source in _sources)
        {
            try
            {
                referenced.UnionWith(await source.ListReferencedSecretsAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // 任何來源的任何失敗都表示參照不完整：記錄後這次不清理，不讓例外結束背景工作
            catch (Exception exception)
#pragma warning restore CA1031
            {
                SourceFailed(_logger, exception, source.GetType().Name);
                return new SecretCleanupResult(Completed: false, 0, 0);
            }
        }

        int deleted = 0;
        int failed = 0;
        foreach (SecretId id in candidates.Where(id => !referenced.Contains(id)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                _secrets.Delete(id);
                deleted++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DeleteFailed(_logger, id.LogPrefix, exception.GetType().Name);
                failed++;
            }
        }

        CleanupCompleted(_logger, deleted, candidates.Count, failed);
        return new SecretCleanupResult(Completed: true, deleted, failed);
    }

    private HashSet<SecretId> FindCandidates(DateTime startedUtc)
    {
        var candidates = new HashSet<SecretId>();
        var directory = new DirectoryInfo(_directory);
        if (!directory.Exists)
        {
            return candidates;
        }

        foreach (FileInfo file in directory.EnumerateFiles())
        {
            // 不是以機密識別碼命名的檔案不是機密儲存寫入的，不處理
            if (SecretFileExtensions.Contains(file.Extension, StringComparer.Ordinal)
                && SecretId.TryParse(Path.GetFileNameWithoutExtension(file.Name), out SecretId id)
                && file.CreationTimeUtc < startedUtc)
            {
                candidates.Add(id);
            }
        }

        return candidates;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Secret cleanup skipped: the references of {Source} could not be read")]
    private static partial void SourceFailed(ILogger logger, Exception exception, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unreferenced secret {SecretPrefix} could not be deleted ({ErrorKind}); it is retried at the next start")]
    private static partial void DeleteFailed(ILogger logger, string secretPrefix, string errorKind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Secret cleanup deleted {Deleted} unreferenced secret(s) of {Candidates} created before this start ({Failed} failed)")]
    private static partial void CleanupCompleted(ILogger logger, int deleted, int candidates, int failed);
}

/// <summary>主機啟動後在背景執行一次機密清理；失敗只記錄，應用程式照常執行。</summary>
public sealed partial class SecretCleanupService : BackgroundService
{
    private readonly SecretCleanup _cleanup;
    private readonly DateTimeOffset _startedAt;
    private readonly ILogger _logger;

    /// <param name="cleanup">清理。</param>
    /// <param name="startedAt">本次啟動的時間；這之後建立的機密不清理。</param>
    /// <param name="logger">日誌。</param>
    public SecretCleanupService(SecretCleanup cleanup, DateTimeOffset startedAt, ILogger<SecretCleanupService> logger)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        ArgumentNullException.ThrowIfNull(logger);
        _cleanup = cleanup;
        _startedAt = startedAt;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // 不佔用主機啟動的執行緒：檔案列舉與刪除都在背景進行
            await Task.Run(() => _cleanup.RunAsync(_startedAt, stoppingToken), stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 應用程式結束：下一次啟動再清理
        }
#pragma warning disable CA1031 // 沒有人等待的背景工作失敗：記錄為錯誤，應用程式繼續執行
        catch (Exception exception)
#pragma warning restore CA1031
        {
            CleanupFailed(_logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Secret cleanup failed; it is retried at the next start")]
    private static partial void CleanupFailed(ILogger logger, Exception exception);
}
