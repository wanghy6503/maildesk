using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage;

/// <summary>
/// 單一寫入者：所有寫入經由一條連線與一個佇列，各在一個交易中執行。
/// </summary>
public interface IStorageWriter
{
    /// <summary>
    /// 排入一個寫入請求並等待它完成。<paramref name="work"/> 在寫入者的執行緒上、一個交易之中同步執行，
    /// 不得等待網路或其他非同步作業。之後依登錄順序呼叫交易參與者、提交，再發布變更集，然後才完成這個工作。
    /// </summary>
    /// <param name="priority">優先級。</param>
    /// <param name="origin">寫入的來源，決定變更集的來源。</param>
    /// <param name="work">交易中要執行的工作；它或任何交易參與者擲出例外時整個交易回復，例外交給呼叫端。</param>
    /// <param name="cancellationToken">在請求開始執行之前取消時不執行；開始之後一律執行到底。</param>
    /// <returns><paramref name="work"/> 的傳回值。</returns>
    Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default);
}

/// <summary>一個進行中的寫入交易。只在寫入工作與交易參與者的執行期間有效。</summary>
public interface IWriteTransaction
{
    WritePriority Priority { get; }

    ChangeOrigin Origin { get; }

    /// <summary>寫入連線。建立命令時要指定 <see cref="Transaction"/>。</summary>
    SqliteConnection Connection { get; }

    SqliteTransaction Transaction { get; }

    /// <summary>提交之後要發布的變更。</summary>
    ChangeSetBuilder Changes { get; }

    /// <summary>
    /// 這個交易專屬的狀態物件，第一次取用時建立，同一個交易中取得的都是同一個實例；
    /// 寫入的程式碼與交易參與者以它交換資訊，例如被動到、提交前要重算的討論串。
    /// </summary>
    T State<T>() where T : class, new();
}

/// <summary>
/// 在每個交易提交之前被呼叫的參與者，例如重算被動到的討論串、維護全文索引。
/// 依登錄的順序呼叫；擲出例外時整個交易回復。
/// </summary>
public interface ITransactionParticipant
{
    void BeforeCommit(IWriteTransaction transaction);
}

/// <summary>變更集的訂閱。</summary>
public interface IChangeSetFeed
{
    /// <summary>
    /// 訂閱之後每次有變更的提交都依序呼叫 <paramref name="handler"/>。處理常式在寫入者的執行緒上執行，
    /// 必須立即返回、不得等待寫入者；它擲出的例外記錄在日誌後忽略。釋放傳回值即取消訂閱。
    /// </summary>
    IDisposable Subscribe(Action<ChangeSet> handler);
}

/// <summary>以唯讀連線讀取資料庫。</summary>
public interface IStorageReader
{
    /// <summary>
    /// 在一個讀取交易中執行 <paramref name="query"/>，看到的是交易中第一個查詢執行時已提交的資料，
    /// 之後同一個交易中的查詢都看到同一份快照。
    /// 不在呼叫端的執行緒上執行。
    /// </summary>
    Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken = default);
}

public static class StorageWriterExtensions
{
    /// <summary>沒有傳回值的寫入請求。</summary>
    public static Task ExecuteAsync(
        this IStorageWriter writer,
        WritePriority priority,
        ChangeOrigin origin,
        Action<IWriteTransaction> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(work);
        return writer.ExecuteAsync(
            priority,
            origin,
            transaction =>
            {
                work(transaction);
                return true;
            },
            cancellationToken);
    }
}
