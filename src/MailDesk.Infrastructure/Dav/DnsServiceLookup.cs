using System.Runtime.InteropServices;

namespace MailDesk.Infrastructure.Dav;

/// <summary>DNS 的服務紀錄（SRV）。</summary>
/// <param name="Target">提供服務的主機；<c>.</c> 表示網域明確宣告沒有這個服務。</param>
/// <param name="Port">連接埠。</param>
/// <param name="Priority">優先順序，數字小的優先。</param>
/// <param name="Weight">同一個優先順序中的權重。</param>
public sealed record DnsServiceRecord(string Target, int Port, int Priority, int Weight);

/// <summary>探索 DAV 服務時查詢 DNS 的服務紀錄與文字紀錄。查詢失敗一律視為沒有紀錄，不擲出例外。</summary>
public interface IDnsServiceLookup
{
    /// <summary><paramref name="name"/>（例如 <c>_carddavs._tcp.example.com</c>）的 SRV 紀錄；沒有或查詢失敗時是空的。</summary>
    Task<IReadOnlyList<DnsServiceRecord>> GetServiceRecordsAsync(string name, CancellationToken cancellationToken);

    /// <summary><paramref name="name"/> 的 TXT 紀錄中的所有字串；沒有或查詢失敗時是空的。</summary>
    Task<IReadOnlyList<string>> GetTextRecordsAsync(string name, CancellationToken cancellationToken);
}

/// <summary>以 Windows 的 DNS 用戶端（<c>DnsQuery_W</c>）查詢，使用系統設定的 DNS 伺服器與快取。</summary>
public sealed partial class WindowsDnsServiceLookup : IDnsServiceLookup
{
    private const ushort TypeText = 0x0010;
    private const ushort TypeService = 0x0021;
    private const uint QueryStandard = 0;
    private const int FreeRecordList = 1;

    /// <summary>
    /// 紀錄的固定欄位（下一筆的指標、名稱的指標、型別與資料長度各 2 位元組、旗標、存活時間、保留各 4 位元組）之後是資料；
    /// 資料以指標的大小對齊，32 與 64 位元的固定欄位長度剛好都是指標大小的倍數。
    /// </summary>
    private static readonly int DataOffset = (2 * IntPtr.Size) + 16;

    public Task<IReadOnlyList<DnsServiceRecord>> GetServiceRecordsAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Task.Run<IReadOnlyList<DnsServiceRecord>>(() => Query(name, TypeService, ReadService), cancellationToken).WaitAsync(cancellationToken);
    }

    public Task<IReadOnlyList<string>> GetTextRecordsAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Task.Run<IReadOnlyList<string>>(() => Query(name, TypeText, ReadText), cancellationToken).WaitAsync(cancellationToken);
    }

    private static List<T> Query<T>(string name, ushort type, Func<nint, IEnumerable<T>> read)
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        int status = DnsQuery(name, type, QueryStandard, 0, out nint records, 0);
        try
        {
            if (status != 0 || records == 0)
            {
                return [];
            }

            var results = new List<T>();
            for (nint record = records; record != 0; record = Marshal.ReadIntPtr(record))
            {
                // 回應可能附帶其他型別的紀錄（例如目標主機的位址），只取查詢的型別
                if ((ushort)Marshal.ReadInt16(record, 2 * IntPtr.Size) == type)
                {
                    results.AddRange(read(record));
                }
            }

            return results;
        }
        finally
        {
            if (records != 0)
            {
                DnsRecordListFree(records, FreeRecordList);
            }
        }
    }

    /// <summary>SRV 的資料：目標主機的指標，之後是優先順序、權重、連接埠各 2 位元組。</summary>
    private static IEnumerable<DnsServiceRecord> ReadService(nint record)
    {
        string? target = Marshal.PtrToStringUni(Marshal.ReadIntPtr(record, DataOffset));
        int offset = DataOffset + IntPtr.Size;
        if (target is null)
        {
            return [];
        }

        return
        [
            new DnsServiceRecord(
                target,
                (ushort)Marshal.ReadInt16(record, offset + 4),
                (ushort)Marshal.ReadInt16(record, offset),
                (ushort)Marshal.ReadInt16(record, offset + 2)),
        ];
    }

    /// <summary>TXT 的資料：字串的數量（4 位元組），之後以指標大小對齊的字串指標陣列。</summary>
    private static IEnumerable<string> ReadText(nint record)
    {
        int count = Marshal.ReadInt32(record, DataOffset);
        var strings = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            if (Marshal.PtrToStringUni(Marshal.ReadIntPtr(record, DataOffset + IntPtr.Size + (i * IntPtr.Size))) is { } text)
            {
                strings.Add(text);
            }
        }

        return strings;
    }

    [LibraryImport("dnsapi.dll", EntryPoint = "DnsQuery_W", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DnsQuery(string name, ushort type, uint options, nint extra, out nint results, nint reserved);

    [LibraryImport("dnsapi.dll", EntryPoint = "DnsRecordListFree")]
    private static partial void DnsRecordListFree(nint records, int freeType);
}
