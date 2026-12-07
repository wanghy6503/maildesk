using System.Globalization;
using System.Text.Json;
using MailDesk.Core.Backup;
using MailDesk.Infrastructure.Profiles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Backup;

/// <summary>
/// 還原到目前的設定檔時的暫存區與換入。還原把結果完整寫到設定檔目錄的 <c>restore-staging</c>，驗證之後寫入完成標記；
/// 應用程式重新啟動，新的程序在開啟設定檔與郵件資料庫之前呼叫 <see cref="ApplyPending"/> 換入暫存區。
/// </summary>
/// <remarks>
/// <para>
/// 換入之前再確認一次目前的設定檔沒有任何帳號、草稿與待寄（暫存之後使用者可能繼續使用了這個設定檔）；有資料時不換入並刪除暫存區。
/// 換入先把原有的項目（郵件資料庫與它的 WAL、內容檔案區、設定檔、機密）移到 <c>before-restore-&lt;當地時間的 yyyyMMdd-HHmm&gt;</c> 保留，
/// 再把暫存區的項目移進來。機密一起保留：還原的設定檔沒有機密（要重新登入），原有的機密留在設定檔目錄中會被啟動時的機密清理當成無主的刪除。
/// 同一個磁碟上的改名是原子的，每個項目不是搬過去了就是還在原處；改名被短暫佔用而拒絕時重試。
/// </para>
/// <para>
/// 開始搬移之前先寫入換入日誌（記下保留的資料夾），全部搬完才刪除完成標記；所以下次啟動時，日誌與完成標記同時存在表示上次換入到一半就中斷，
/// 依日誌恢復原有的檔案；只有日誌表示換入（或恢復）已經完成、只剩暫存區沒有刪完。沒有完成標記的暫存區是沒有寫完的還原，直接刪除。
/// 換入途中失敗時同樣恢復原有的檔案並刪除暫存區，啟動照常以原有的資料進行；恢復可以重複執行，連恢復都失敗時擲出例外，
/// 讓應用程式不要在換到一半的資料上啟動，下次啟動再恢復一次。
/// </para>
/// </remarks>
public static partial class RestoreStaging
{
    /// <summary>暫存區在設定檔目錄中的名稱。</summary>
    public const string DirectoryName = "restore-staging";

    /// <summary>暫存區寫完並驗證之後寫入的完成標記：<c>{"items": [暫存區中要換入的項目]}</c>。</summary>
    public const string CompleteMarkerFileName = "restore-complete.json";

    /// <summary>開始換入之前寫入的換入日誌：<c>{"setAside": 保留原有項目的資料夾名稱}</c>。</summary>
    public const string SwapJournalFileName = "restore-swap.json";

    /// <summary>保留原有項目的資料夾名稱的前置字串。</summary>
    public const string SetAsidePrefix = "before-restore-";

    private const string TemporarySuffix = ".tmp";

    /// <summary>暫存區中可以換入的項目。</summary>
    private static readonly string[] StageableItems = ["mail.db", "content", "settings.json"];

    /// <summary>換入時移到保留資料夾的原有項目，依搬移的順序。</summary>
    private static readonly string[] OriginalItems = ["mail.db", "mail.db-wal", "mail.db-shm", "content", "settings.json", "secrets"];

    /// <summary>改名或刪除被拒絕時的重試間隔，合計不到一秒。</summary>
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(400),
    ];

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>設定檔的暫存區位置。</summary>
    public static string StagingDirectory(ProfileLayout profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Path.Combine(profile.Root, DirectoryName);
    }

    /// <summary>
    /// 啟動時呼叫一次，必須在開啟設定檔與郵件資料庫（包含執行移轉）之前、取得單一執行個體之後：
    /// 有寫完的暫存區時換入；沒有寫完的刪除；上次中斷的換入恢復原有的檔案。
    /// </summary>
    /// <param name="profile">設定檔目錄。</param>
    /// <param name="timeProvider">保留資料夾名稱中的當地時間。</param>
    /// <param name="logger">日誌；只記錄結果與保留資料夾的名稱。</param>
    /// <returns>換入的結果。</returns>
    /// <exception cref="IOException">換入失敗之後連原有的檔案都無法恢復；應用程式不應繼續啟動。</exception>
    /// <exception cref="UnauthorizedAccessException">同上。</exception>
    public static RestoreSwapOutcome ApplyPending(ProfileLayout profile, TimeProvider timeProvider, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        string staging = StagingDirectory(profile);
        if (!Directory.Exists(staging))
        {
            return RestoreSwapOutcome.None;
        }

        string marker = Path.Combine(staging, CompleteMarkerFileName);
        string journal = Path.Combine(staging, SwapJournalFileName);
        if (File.Exists(journal))
        {
            string setAside = ReadJournal(journal);
            if (File.Exists(marker))
            {
                // 完成標記的刪除沒有寫進磁碟（例如沒有日誌的檔案系統在刪除之後當機），而換入的資料庫已經被開啟過：
                // 換入其實已經完成，不能再恢復，否則之後的變更會被搬走，換入的資料庫的 WAL 也會留在原有的資料庫旁
                if (RestoredDatabaseWasOpened(profile, staging))
                {
                    TryDelete(staging, logger);
                    SwapApplied(logger, setAside);
                    return new RestoreSwapOutcome(RestoreSwapStatus.Applied, setAside);
                }

                // 上次換入到一半就中斷（例如當機或斷電）：恢復原有的檔案。讀不出要換入的項目時無法分辨哪些是搬進來的，不能繼續
                IReadOnlyList<string> interrupted = ReadMarker(marker) ?? throw new IOException("The restore staging marker could not be read.");
                RollBack(profile, staging, interrupted, setAside);
                TryDelete(staging, logger);
                InterruptedSwapRolledBack(logger, setAside);
                return new RestoreSwapOutcome(RestoreSwapStatus.RolledBack, null);
            }

            // 換入或恢復已經完成，只剩暫存區沒有刪完；恢復之後保留資料夾已經移除
            TryDelete(staging, logger);
            return Exists(Path.Combine(profile.Root, setAside))
                ? new RestoreSwapOutcome(RestoreSwapStatus.Applied, setAside)
                : new RestoreSwapOutcome(RestoreSwapStatus.Discarded, null);
        }

        // 從這裡到開始搬移之前，任何失敗都只是不換入：原有的檔案沒有被碰過，應用程式照常以它們啟動
        IReadOnlyList<string>? staged = File.Exists(marker) ? ReadMarker(marker) : null;
        if (staged is null || !staged.All(item => Exists(Path.Combine(staging, item))))
        {
            TryDelete(staging, logger);
            IncompleteStagingDiscarded(logger);
            return new RestoreSwapOutcome(RestoreSwapStatus.Discarded, null);
        }

        // 暫存之後到重新啟動之間，使用者可能已經在這個設定檔加入帳號、草稿或待寄；換入會把它們移開，所以換入之前再確認一次
        if (!HasNoUserData(profile, logger))
        {
            TryDelete(staging, logger);
            SwapRefused(logger);
            return new RestoreSwapOutcome(RestoreSwapStatus.Refused, null);
        }

        string folder = SetAsideName(profile, timeProvider);
        try
        {
            WriteAtomically(journal, JsonSerializer.SerializeToUtf8Bytes(new Journal(folder), Json));
            Swap(profile, staging, staged, folder);

            // 完成標記最先刪除：刪除它之後，下次啟動只會把剩下的暫存區當成已經完成
            Retry(() => File.Delete(marker));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 恢復也失敗時例外傳出去：不在換到一半的資料上啟動，下次啟動依日誌再恢復一次
            SwapFailed(logger, exception);
            RollBack(profile, staging, staged, folder);
            TryDelete(staging, logger);
            return new RestoreSwapOutcome(RestoreSwapStatus.RolledBack, null);
        }

        TryDelete(staging, logger);
        SwapApplied(logger, folder);
        return new RestoreSwapOutcome(RestoreSwapStatus.Applied, folder);
    }

    /// <summary>暫存區寫完並驗證之後寫入完成標記，列出暫存區中要換入的項目。資料庫必須是單一個檔案（沒有 WAL）。</summary>
    internal static void MarkComplete(string staging)
    {
        if (File.Exists(Path.Combine(staging, "mail.db-wal")))
        {
            throw new InvalidOperationException("The staged mail database still has a write-ahead log.");
        }

        List<string> items = [.. StageableItems.Where(item => Exists(Path.Combine(staging, item)))];
        if (!items.Contains("mail.db"))
        {
            throw new InvalidOperationException("The staging area has no mail database.");
        }

        WriteAtomically(Path.Combine(staging, CompleteMarkerFileName), JsonSerializer.SerializeToUtf8Bytes(new Marker(items), Json));
    }

    /// <summary>刪除暫存區；先刪除完成標記，刪到一半中斷時下次啟動把剩下的當成沒有寫完的暫存區。</summary>
    internal static void Delete(string staging)
    {
        if (!Directory.Exists(staging))
        {
            return;
        }

        File.Delete(Path.Combine(staging, CompleteMarkerFileName));
        Directory.Delete(staging, recursive: true);
    }

    private static void Swap(ProfileLayout profile, string staging, IReadOnlyList<string> staged, string folder)
    {
        string setAside = Path.Combine(profile.Root, folder);
        Directory.CreateDirectory(setAside);
        foreach (string item in OriginalItems)
        {
            Move(Path.Combine(profile.Root, item), Path.Combine(setAside, item));
        }

        foreach (string item in staged)
        {
            Move(Path.Combine(staging, item), Path.Combine(profile.Root, item));
        }
    }

    /// <summary>
    /// 恢復原有的檔案：已經從暫存區搬進來的項目搬回暫存區，保留資料夾中的項目放回原處，最後移除空的保留資料夾。
    /// 換入時原有的項目全部搬走之後才開始搬入，所以暫存區裡已經沒有、而設定檔目錄中有的同名項目一定是搬進來的。
    /// 搬回暫存區（而不是刪除）讓恢復可以重複執行：恢復到一半中斷，下次啟動再執行一次得到同樣的結果，不會把放回原處的檔案當成搬進來的。
    /// </summary>
    private static void RollBack(ProfileLayout profile, string staging, IReadOnlyList<string> staged, string folder)
    {
        string setAside = Path.Combine(profile.Root, folder);
        foreach (string item in OriginalItems)
        {
            string current = Path.Combine(profile.Root, item);
            string stagedCopy = Path.Combine(staging, item);
            if (staged.Contains(item, StringComparer.Ordinal) && !Exists(stagedCopy) && Exists(current))
            {
                Move(current, stagedCopy);
            }

            Move(Path.Combine(setAside, item), current);
        }

        if (Directory.Exists(setAside) && !Directory.EnumerateFileSystemEntries(setAside).Any())
        {
            Directory.Delete(setAside);
        }
    }

    /// <summary>
    /// 換入的資料庫已經被應用程式開啟過：資料庫已經從暫存區搬進來，旁邊卻有它以 WAL 開啟時才會產生的檔案。
    /// 換入途中的資料庫是回復日誌模式的單一檔案，原有資料庫的 WAL 在搬入任何東西之前就已經移開，所以換入到一半的狀態不會符合。
    /// </summary>
    private static bool RestoredDatabaseWasOpened(ProfileLayout profile, string staging) =>
        File.Exists(profile.DatabaseFile)
        && !Exists(Path.Combine(staging, "mail.db"))
        && (File.Exists(profile.DatabaseFile + "-wal") || File.Exists(profile.DatabaseFile + "-shm"));

    /// <summary>
    /// 目前的設定檔沒有任何帳號、草稿與待寄（本機封存的郵件屬於本機封存帳號，也包含在帳號之中）。
    /// 以唯讀連線讀取，不移轉也不改變資料庫；沒有資料庫時是空的，無法讀取時視為有資料（不換入）。
    /// </summary>
    private static bool HasNoUserData(ProfileLayout profile, ILogger logger)
    {
        if (!File.Exists(profile.DatabaseFile))
        {
            return true;
        }

        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = profile.DatabaseFile,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            connection.Open();
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
            return BackupInventoryQueries.Counts(connection, transaction, localArchive: null).HasNoUserData;
        }
        catch (SqliteException exception)
        {
            CurrentProfileUnreadable(logger, exception);
            return false;
        }
    }

    /// <summary>保留資料夾的名稱；同一分鐘內再次換入時加上序號，不覆寫先前保留的檔案。</summary>
    private static string SetAsideName(ProfileLayout profile, TimeProvider timeProvider)
    {
        string stamp = timeProvider.GetLocalNow().ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
        string name = SetAsidePrefix + stamp;
        for (int suffix = 2; Exists(Path.Combine(profile.Root, name)); suffix++)
        {
            name = string.Create(CultureInfo.InvariantCulture, $"{SetAsidePrefix}{stamp}-{suffix}");
        }

        return name;
    }

    /// <summary>完成標記列出的項目；標記讀不到、內容不合法或有不認得的項目時傳回 <see langword="null"/>。</summary>
    private static IReadOnlyList<string>? ReadMarker(string path)
    {
        try
        {
            Marker? marker = JsonSerializer.Deserialize<Marker>(File.ReadAllBytes(path), Json);

            // 只接受已知的項目名稱：標記不會讓換入碰到設定檔目錄中的其他東西
            return marker?.Items is { Count: > 0 } items && items.All(item => StageableItems.Contains(item, StringComparer.Ordinal)) && items.Distinct(StringComparer.Ordinal).Count() == items.Count
                ? items
                : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string ReadJournal(string path)
    {
        Journal? journal;
        try
        {
            journal = JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(path), Json);
        }
        catch (JsonException exception)
        {
            throw new IOException("The restore swap journal could not be read.", exception);
        }

        return journal?.SetAside is { } folder && folder.StartsWith(SetAsidePrefix, StringComparison.Ordinal) && folder.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            ? folder
            : throw new IOException("The restore swap journal is not valid.");
    }

    /// <summary>先完整寫到暫存檔並寫到磁碟，再改名：檔案不是不存在，就是完整的。</summary>
    private static void WriteAtomically(string path, byte[] content)
    {
        string temporary = path + TemporarySuffix;
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>搬移檔案或資料夾；來源不存在時不做任何事。同一個磁碟上的改名是原子的。</summary>
    private static void Move(string from, string to) => Retry(() =>
    {
        if (Directory.Exists(from))
        {
            Directory.Move(from, to);
        }
        else if (File.Exists(from))
        {
            File.Move(from, to);
        }
    });

    /// <summary>
    /// 防毒軟體、搜尋索引或同步工具會短暫開著剛寫好的檔案，讓改名或刪除被拒絕；這種佔用很快就結束，所以短暫重試，持續被佔用才擲出例外。
    /// </summary>
    private static void Retry(Action action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException) && attempt < RetryDelays.Length)
            {
                Thread.Sleep(RetryDelays[attempt]);
            }
        }
    }

    private static void TryDelete(string staging, ILogger logger)
    {
        try
        {
            Delete(staging);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 換入已經完成：剩下的暫存區沒有完成標記，下次啟動再刪除
            StagingNotDeleted(logger, exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The restored data was swapped into the profile; the original files are kept in {SetAsideFolder}")]
    private static partial void SwapApplied(ILogger logger, string setAsideFolder);

    [LoggerMessage(Level = LogLevel.Error, Message = "Swapping in the restored data failed; the original files are put back")]
    private static partial void SwapFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An interrupted swap of restored data was found; the original files were put back from {SetAsideFolder}")]
    private static partial void InterruptedSwapRolledBack(ILogger logger, string setAsideFolder);

    [LoggerMessage(Level = LogLevel.Information, Message = "An incomplete restore staging area was deleted")]
    private static partial void IncompleteStagingDiscarded(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The restored data was not swapped in: the profile gained accounts, drafts or outbox items after the restore was staged")]
    private static partial void SwapRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The profile's mail database could not be read before swapping in restored data; the restore was not swapped in")]
    private static partial void CurrentProfileUnreadable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The restore staging area could not be deleted after the swap ({ErrorKind}); it is deleted at the next start")]
    private static partial void StagingNotDeleted(ILogger logger, string errorKind);

    private sealed record Marker(IReadOnlyList<string> Items);

    private sealed record Journal(string SetAside);
}
