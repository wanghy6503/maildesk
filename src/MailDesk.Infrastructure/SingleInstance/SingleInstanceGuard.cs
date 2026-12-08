using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MailDesk.Infrastructure.SingleInstance;

/// <summary>
/// 確保同一個範圍（一個設定檔目錄）同時只有一個執行個體，並讓後啟動的執行個體把自己的啟動參數交給先啟動的那一個。
/// 兩個執行個體同時寫入同一個設定檔會破壞資料，因此範圍以設定檔目錄為準，不同的設定檔可以各自執行。
/// </summary>
/// <remarks>
/// <para>
/// 鎖與傳遞參數的通道是同一個具名管道：系統保證同名的管道只有一個行程能建立第一個實例，建立成功的就是第一個執行個體。
/// 管道由行程持有，行程結束時由系統回收，所以不會因為當機而留下無主的鎖，也沒有必須在特定執行緒釋放的限制。
/// </para>
/// <para>
/// 每處理完一次連線就換一個新的管道實例，並且先建立新的才關閉舊的，讓這個名稱從頭到尾都有人持有。
/// 沿用同一個實例行不通：對方若在被接受之前就離開，實例會停在無法再等待連線、也無法重設的狀態。
/// </para>
/// <para>
/// 傳遞採一問一答：後啟動的一方送出參數後等待確認才算送達，因此第一個執行個體還在啟動、尚未開始等待時送出的參數不會遺失。
/// </para>
/// </remarks>
public sealed class SingleInstanceGuard : IDisposable
{
    // 啟動參數只是短短幾個字串；設上限是為了不讓同一位使用者的其他程式藉這個管道塞入大量資料
    private const int MaxMessageBytes = 64 * 1024;
    private const byte Accepted = 1;
    private const byte Rejected = 0;

    // 單次交換的時限：對方連上後不送資料或不關閉時，不能讓等待永遠卡住
    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(5);

    private readonly string _pipeName;
    private NamedPipeServerStream? _server;

    private SingleInstanceGuard(NamedPipeServerStream? server, string pipeName)
    {
        _server = server;
        _pipeName = pipeName;
    }

    /// <summary>這個執行個體是否為該範圍內第一個啟動的。</summary>
    public bool IsPrimary { get; private init; }

    public static SingleInstanceGuard Acquire(string scope)
    {
        ArgumentException.ThrowIfNullOrEmpty(scope);

        // 名稱由範圍的雜湊組成：路徑本身含有不能出現在管道名稱裡的字元，長度也可能超過上限
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(scope.ToUpperInvariant()));
        string name = "MailDesk-" + Convert.ToHexString(hash, 0, 16);

        try
        {
            return new SingleInstanceGuard(CreateServer(name, PipeOptions.FirstPipeInstance), name) { IsPrimary = true };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 同名的管道已經存在：另一個執行個體先啟動了
            return new SingleInstanceGuard(null, name);
        }
    }

    /// <summary>
    /// 由第一個執行個體呼叫：持續等待後續執行個體送來的啟動參數，每收到一次就呼叫 <paramref name="onActivation"/>。
    /// 直到 <paramref name="cancellationToken"/> 取消才結束；處置這個物件之前要先取消並等它結束。
    /// </summary>
    public async Task ListenAsync(Func<IReadOnlyList<string>, Task> onActivation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onActivation);
        if (!IsPrimary)
        {
            throw new InvalidOperationException("Only the primary instance listens for activations.");
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream server = _server ?? throw new ObjectDisposedException(nameof(SingleInstanceGuard));
            IReadOnlyList<string>? arguments = null;
            try
            {
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                using CancellationTokenSource exchange = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                exchange.CancelAfter(ExchangeTimeout);
                arguments = await ReadArgumentsAsync(server, exchange.Token).ConfigureAwait(false);
                await server.WriteAsync(new[] { arguments is null ? Rejected : Accepted }, exchange.Token).ConfigureAwait(false);

                // 等對方讀完確認並關閉它那一端，再關閉這一端
                _ = await server.ReadAsync(new byte[1], exchange.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException)
            {
                // 對方逾時、中途離開或送來不完整的資料；這次交換作廢，繼續等下一個
            }

            _server = CreateServer(_pipeName, PipeOptions.None);
            await server.DisposeAsync().ConfigureAwait(false);

            if (arguments is not null)
            {
                await onActivation(arguments).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 由後啟動的執行個體呼叫：把啟動參數交給第一個執行個體，並等它確認收到。
    /// 時限內沒有得到確認時回傳 <see langword="false"/>。
    /// </summary>
    public async Task<bool> NotifyPrimaryAsync(IReadOnlyList<string> arguments, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(arguments);
        byte[] header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);

        using CancellationTokenSource deadline = new(timeout);
        NamedPipeClientStream client = new(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using (client.ConfigureAwait(false))
        {
            try
            {
                await client.ConnectAsync(deadline.Token).ConfigureAwait(false);
                await client.WriteAsync(header, deadline.Token).ConfigureAwait(false);
                await client.WriteAsync(payload, deadline.Token).ConfigureAwait(false);

                byte[] reply = new byte[1];
                int read = await client.ReadAsync(reply, deadline.Token).ConfigureAwait(false);
                return read == 1 && reply[0] == Accepted;
            }
            catch (Exception exception) when (exception is OperationCanceledException or TimeoutException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    public void Dispose()
    {
        _server?.Dispose();
        _server = null;
    }

    // 管道設有緩衝區：沒有緩衝時，寫入要等對方讀取才會完成，一方不照順序收送就會讓雙方互相等待
    private static NamedPipeServerStream CreateServer(string name, PipeOptions extraOptions) => new(
        name,
        PipeDirection.InOut,
        maxNumberOfServerInstances: 2,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | extraOptions,
        inBufferSize: MaxMessageBytes + sizeof(int),
        outBufferSize: 16);

    private static async Task<IReadOnlyList<string>?> ReadArgumentsAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] header = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 0 or > MaxMessageBytes)
        {
            return null;
        }

        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);

        try
        {
            // 陣列中的 null 不是任何啟動參數；交出去會讓之後的解析失敗，連帶停止接收之後的轉送
            string[]? arguments = JsonSerializer.Deserialize<string[]>(payload);
            return arguments is not null && Array.TrueForAll(arguments, argument => argument is not null) ? arguments : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
