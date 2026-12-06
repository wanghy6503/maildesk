using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>以 SQLite 的中斷取消連線上正在執行的敘述（Microsoft.Data.Sqlite 的命令本身不能取消）。</summary>
internal static class SqliteInterrupt
{
    /// <summary>
    /// 執行 <paramref name="work"/>；<paramref name="cancellationToken"/> 取消時中斷連線上正在執行的敘述。
    /// 敘述之間的中斷沒有效果（SQLite 只中斷正在執行的敘述），所以 <paramref name="work"/> 在敘述之間也要檢查取消。
    /// 返回之前取消註冊，之後連線交還讀取端時不會再被中斷。
    /// </summary>
    /// <exception cref="OperationCanceledException">在開始之前或執行之中被取消。</exception>
    public static T Run<T>(SqliteConnection connection, Func<T> work, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CancellationTokenRegistration registration = cancellationToken.Register(
            static state => raw.sqlite3_interrupt(((SqliteConnection)state!).Handle),
            connection);
        try
        {
            return work();
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == raw.SQLITE_INTERRUPT && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("The query was interrupted.", exception, cancellationToken);
        }
        finally
        {
            // 等待正在執行的中斷回呼結束，之後不會再有中斷
            registration.Dispose();
        }
    }
}
