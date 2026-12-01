using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using MailDesk.ProtocolTesting.Net;

namespace MailDesk.ProtocolTesting.Replay;

/// <summary>
/// 依 <see cref="ImapScript"/> 重播一段 IMAP 對話的行程內伺服器，用來重現真實容器做不到的供應者行為與伺服器特例。
/// 只服務一條連線：送出腳本中的伺服器行，並逐行核對用戶端送來的內容。
/// 不一致時回給用戶端一個說明差異的 <c>BAD</c>（或 <c>BYE</c>）後斷線，並讓 <see cref="Completion"/> 以
/// <see cref="ImapScriptMismatchException"/> 失敗。
/// </summary>
public sealed class ScriptedImapServer : IAsyncDisposable
{
    /// <summary>等待用戶端送出下一行的上限；超過代表腳本少了伺服器該送的行，或用戶端的行為與腳本不同。</summary>
    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(10);

    private readonly ImapScript _script;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _completion;
    private volatile bool _completionObserved;
    private Task _closing = Task.CompletedTask;

    private ScriptedImapServer(ImapScript script)
    {
        _script = script;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _completion = RunAsync(_shutdown.Token);
    }

    public string Host { get; } = IPAddress.Loopback.ToString();

    public int Port { get; }

    /// <summary>
    /// 整段腳本播放完畢、伺服器關閉連線時完成；用戶端的行為與腳本不一致時以 <see cref="ImapScriptMismatchException"/> 失敗。
    /// 測試在用戶端操作結束後等待它。若測試從未讀取這個屬性（例如用戶端先擲出例外），釋放伺服器時會改擲出不一致的例外，
    /// 讓真正的原因出現在測試結果中。
    /// </summary>
    public Task Completion
    {
        get
        {
            _completionObserved = true;
            return _completion;
        }
    }

    public static ScriptedImapServer Start(ImapScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        return new ScriptedImapServer(script);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_shutdown.IsCancellationRequested)
        {
            await _shutdown.CancelAsync();
        }

        _listener.Dispose();
        Exception? failure = null;
        try
        {
            await _completion;
        }
        catch (Exception ex) when (ex is ImapScriptMismatchException or FormatException)
        {
            failure = ex;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // 測試結束時用戶端未連線或連線已中斷，不是腳本的問題
        }

        await _closing;
        _shutdown.Dispose();
        if (failure is not null && !_completionObserved)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        Socket socket = await _listener.AcceptSocketAsync(cancellationToken);
        socket.NoDelay = true;
        var stream = new NetworkStream(socket, ownsSocket: true);
        try
        {
            await PlayAsync(stream, new ProtocolReader(stream), cancellationToken);
        }
        finally
        {
            _closing = CloseGracefullyAsync(socket, stream, cancellationToken);
        }
    }

    /// <summary>
    /// 先送出 FIN，再讀掉用戶端已送出但腳本沒有讀取的資料，直到用戶端關閉或伺服器被釋放。
    /// 若直接關閉仍有未讀資料的 socket，系統會送出 RST，用戶端可能因此收不到最後的 BAD 或 BYE。
    /// 這段收尾在背景進行，不延後 <see cref="Completion"/>。
    /// </summary>
    private static async Task CloseGracefullyAsync(Socket socket, NetworkStream stream, CancellationToken cancellationToken)
    {
        try
        {
            socket.Shutdown(SocketShutdown.Send);
            byte[] buffer = new byte[4096];
            while (await stream.ReadAsync(buffer, cancellationToken) > 0)
            {
            }
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            // 用戶端已經關閉，或伺服器正在釋放
        }
        finally
        {
            await stream.DisposeAsync();
        }
    }

    private async Task PlayAsync(NetworkStream stream, ProtocolReader reader, CancellationToken cancellationToken)
    {
        IReadOnlyList<ImapScript.ScriptStep> steps = _script.Steps;
        string? lastTag = null;
        long pendingLiteral = -1;
        for (int i = 0; i < steps.Count; i++)
        {
            switch (steps[i])
            {
                case ImapScript.ServerLineStep server:
                    if (lastTag is null && server.Text.Contains(ImapScript.TagToken, StringComparison.Ordinal))
                    {
                        throw new FormatException($"Script line {server.LineNumber} uses {ImapScript.TagToken} before any client line supplied a tag.");
                    }

                    string text = lastTag is null ? server.Text : server.Text.Replace(ImapScript.TagToken, lastTag, StringComparison.Ordinal);
                    await stream.WriteAsync(ProtocolText.EncodeLine(text), cancellationToken);
                    if (server.Literal is not null)
                    {
                        await stream.WriteAsync(server.Literal, cancellationToken);
                    }

                    break;

                case ImapScript.ClientLineStep client:
                    byte[] line = await ReadFromClientAsync(token => reader.ReadLineAsync(token), client, stream, lastTag, cancellationToken);
                    string actual = ProtocolText.Decode(line);
                    Match match = client.Pattern.Match(actual);
                    if (!match.Success)
                    {
                        throw await FailAsync(stream, client, actual, FirstToken(actual), cancellationToken);
                    }

                    if (match.Groups["tag"].Success)
                    {
                        lastTag = match.Groups["tag"].Value;
                    }

                    pendingLiteral = ProtocolText.TryGetLiteralLength(actual, out long length) ? length : -1;
                    bool literalDescribed = steps.Skip(i + 1).FirstOrDefault(s => s is not ImapScript.ServerLineStep) is ImapScript.ClientLiteralStep;
                    if (pendingLiteral >= 0 && !literalDescribed)
                    {
                        throw await FailAsync(stream, client, $"{actual} (followed by a literal the script does not describe)", FirstToken(actual), cancellationToken);
                    }

                    break;

                case ImapScript.ClientLiteralStep literal:
                    if (pendingLiteral < 0)
                    {
                        throw await FailAsync(stream, literal, "(no literal announced by the previous client line)", lastTag, cancellationToken);
                    }

                    long expectedLength = pendingLiteral;
                    pendingLiteral = -1;
                    byte[] payload = await ReadFromClientAsync(
                        async token => await reader.ReadExactAsync(expectedLength, token),
                        literal,
                        stream,
                        lastTag,
                        cancellationToken);
                    string content = Encoding.UTF8.GetString(payload);
                    if (!literal.Pattern.IsMatch(content))
                    {
                        throw await FailAsync(stream, literal, content, lastTag, cancellationToken);
                    }

                    break;
            }
        }
    }

    /// <summary>在時限內讀取用戶端的資料；用戶端斷線或逾時都視為與腳本不一致。</summary>
    private static async Task<byte[]> ReadFromClientAsync(
        Func<CancellationToken, Task<byte[]?>> read,
        ImapScript.ScriptStep step,
        NetworkStream stream,
        string? lastTag,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ClientTimeout);
        byte[]? result;
        try
        {
            result = await read(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw await FailAsync(stream, step, $"(nothing within {ClientTimeout.TotalSeconds:0} seconds)", lastTag, cancellationToken);
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException)
        {
            result = null;
        }

        return result ?? throw new ImapScriptMismatchException(step.LineNumber, ImapScript.Describe(step), "(client closed the connection)");
    }

    /// <summary>告訴用戶端腳本在哪裡不一致，並回傳要擲出的例外。</summary>
    private static async Task<ImapScriptMismatchException> FailAsync(
        NetworkStream stream,
        ImapScript.ScriptStep step,
        string actual,
        string? tag,
        CancellationToken cancellationToken)
    {
        var exception = new ImapScriptMismatchException(step.LineNumber, ImapScript.Describe(step), actual);
        string reply = string.IsNullOrEmpty(tag) ? $"* BYE {exception.SingleLineMessage}" : $"{tag} BAD {exception.SingleLineMessage}";
        try
        {
            await stream.WriteAsync(ProtocolText.EncodeLine(reply), cancellationToken);
        }
        catch (IOException)
        {
            // 用戶端已經斷線時只能透過 Completion 回報
        }

        return exception;
    }

    private static string FirstToken(string line)
    {
        int space = line.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? line : line[..space];
    }
}
