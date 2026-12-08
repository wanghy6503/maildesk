using System.Diagnostics;
using System.Net.NetworkInformation;
using MailDesk.Infrastructure.Profiles;
using Microsoft.Data.Sqlite;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>需要測試伺服器的量測共用的觀察：連到伺服器的連線數與應用程式已經存下的郵件數。</summary>
internal static class PerfServer
{
    /// <summary>
    /// 目前連到本機連接埠 <paramref name="port"/>（量測在應用程式與伺服器之間架的代理）而且已建立的 TCP 連線數。
    /// 代理只服務受測的應用程式，所以這就是伺服器看到的連線數；代理接受過的累計連線數不代表目前開著的數量。
    /// </summary>
    public static int OpenConnections(int port) =>
        IPGlobalProperties.GetIPGlobalProperties()
            .GetActiveTcpConnections()
            .Count(connection => connection.State == TcpState.Established && connection.RemoteEndPoint.Port == port);

    /// <summary>以唯讀方式開啟設定檔的郵件資料庫，回傳已存下的郵件數；資料庫還不存在時是 0。</summary>
    public static int StoredMessages(string profileDirectory)
    {
        string database = ProfileLayout.Resolve(profileDirectory).DatabaseFile;
        if (!File.Exists(database))
        {
            return 0;
        }

        var builder = new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM message";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 等到存下的郵件數達到 <paramref name="expected"/>，或連續 <paramref name="quiet"/> 沒有再增加（同步只取部分範圍時）；
    /// 回傳最後的數量、是否達到預期與花費的時間。
    /// </summary>
    public static (int Stored, bool Complete, TimeSpan Elapsed) WaitForStoredMessages(string profileDirectory, int expected, TimeSpan quiet, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        int last = -1;
        var unchanged = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            int stored = StoredMessages(profileDirectory);
            if (stored >= expected)
            {
                return (stored, true, watch.Elapsed);
            }

            if (stored != last)
            {
                last = stored;
                unchanged.Restart();
            }
            else if (stored > 0 && unchanged.Elapsed >= quiet)
            {
                return (stored, false, watch.Elapsed - unchanged.Elapsed);
            }

            Thread.Sleep(500);
        }

        return (Math.Max(last, 0), false, watch.Elapsed);
    }
}
