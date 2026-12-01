using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MailDesk.ProtocolTesting.Net;

namespace MailDesk.ProtocolTesting.Smtp;

/// <summary>
/// 可編寫行為的行程內 SMTP 伺服器，只監聽 127.0.0.1 的臨時連接埠。預設接受任何帳號密碼與任何郵件並完整保存；
/// 測試可以要求它在指定節點拒絕、斷線或延遲回覆，用來重現寄送狀態機最難處理的時序，
/// 例如「郵件內容已完整送出，但最終回覆遺失」。設定的故障對之後的每一條連線都有效，請在用戶端連線前設定好。
/// 只支援純文字連線，不支援 STARTTLS 與 CHUNKING（BDAT）。
/// </summary>
public sealed class ScriptedSmtpServer : IAsyncDisposable
{
    private const string ServerName = "smtp.example.com";

    private readonly SmtpServerOptions _options;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _lock = new();
    private readonly Dictionary<SmtpStage, string> _rejections = [];
    private readonly Dictionary<string, string> _recipientRejections = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<SmtpStage> _drops = [];
    private readonly Dictionary<SmtpStage, TimeSpan> _delays = [];
    private readonly List<ReceivedSmtpMessage> _messages = [];
    private readonly List<SmtpStage> _dropped = [];
    private readonly List<(Socket Socket, Task Task)> _sessions = [];
    private readonly TaskCompletionSource<ReceivedSmtpMessage> _messageReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<SmtpStage> _connectionDropped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _acceptLoop;
    private long? _dropInBodyAfter;
    private Exception? _failure;

    private ScriptedSmtpServer(SmtpServerOptions options)
    {
        _options = options;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = AcceptLoopAsync(_shutdown.Token);
    }

    public string Host { get; } = IPAddress.Loopback.ToString();

    public int Port { get; }

    /// <summary>目前為止完整收到的郵件（包含被拒絕或回覆前斷線的）。</summary>
    public IReadOnlyList<ReceivedSmtpMessage> Messages
    {
        get
        {
            lock (_lock)
            {
                return [.. _messages];
            }
        }
    }

    /// <summary>目前為止依設定主動斷線的節點。</summary>
    public IReadOnlyList<SmtpStage> Drops
    {
        get
        {
            lock (_lock)
            {
                return [.. _dropped];
            }
        }
    }

    /// <summary>第一封郵件完整收到時完成；此時伺服器尚未送出最終回覆。</summary>
    public Task<ReceivedSmtpMessage> MessageReceived => _messageReceived.Task;

    /// <summary>伺服器第一次依設定主動斷線、且 socket 已關閉時完成，結果是斷線的節點。</summary>
    public Task<SmtpStage> ConnectionDropped => _connectionDropped.Task;

    public static ScriptedSmtpServer Start(SmtpServerOptions? options = null) => new(options ?? new SmtpServerOptions());

    /// <summary>在指定節點以 <paramref name="code"/> 與 <paramref name="text"/> 拒絕。在 <see cref="SmtpStage.RcptTo"/> 會拒絕所有收件者。</summary>
    public void RejectAt(SmtpStage stage, int code, string text)
    {
        if (stage == SmtpStage.Body)
        {
            throw new ArgumentException("The body has no reply to reject; reject at EndOfData instead.", nameof(stage));
        }

        lock (_lock)
        {
            _rejections[stage] = Reply(code, text);
        }
    }

    /// <summary>只拒絕這位收件者的 RCPT TO，其他收件者照常接受。</summary>
    public void RejectRecipient(string address, int code, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        lock (_lock)
        {
            _recipientRejections[address] = Reply(code, text);
        }
    }

    /// <summary>
    /// 在指定節點的回覆送出之前關閉連線。<see cref="SmtpStage.Greeting"/> 表示連線後不送歡迎訊息就關閉；
    /// <see cref="SmtpStage.EndOfData"/> 表示郵件內容已完整收到，但不送最終回覆就關閉。
    /// </summary>
    public void DropAt(SmtpStage stage)
    {
        if (stage == SmtpStage.Body)
        {
            throw new ArgumentException("Use DropInBody to drop the connection in the middle of the body.", nameof(stage));
        }

        lock (_lock)
        {
            _drops.Add(stage);
        }
    }

    /// <summary>郵件內容收到至少 <paramref name="afterBytes"/> 個位元組（尚未收到結尾）時關閉連線。</summary>
    public void DropInBody(long afterBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(afterBytes);
        lock (_lock)
        {
            _dropInBodyAfter = afterBytes;
        }
    }

    /// <summary>指定節點的回覆延遲這麼久才送出（拒絕回覆同樣延遲）。</summary>
    public void DelayReply(SmtpStage stage, TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        lock (_lock)
        {
            _delays[stage] = delay;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_shutdown.IsCancellationRequested)
        {
            await _shutdown.CancelAsync();
        }

        _listener.Dispose();
        await _acceptLoop;

        (Socket Socket, Task Task)[] sessions;
        lock (_lock)
        {
            sessions = [.. _sessions];
        }

        foreach ((Socket socket, _) in sessions)
        {
            socket.Dispose();
        }

        await Task.WhenAll(sessions.Select(s => s.Task));
        _shutdown.Dispose();

        if (_failure is not null)
        {
            throw new InvalidOperationException("The scripted SMTP server failed while handling a session.", _failure);
        }
    }

    private static string Reply(int code, string text)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(code, 200);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(code, 599);
        return string.Create(CultureInfo.InvariantCulture, $"{code} {text}");
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Socket socket;
            try
            {
                socket = await _listener.AcceptSocketAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            socket.NoDelay = true;
            Task session = RunSessionAsync(socket, cancellationToken);
            lock (_lock)
            {
                _sessions.Add((socket, session));
            }
        }
    }

    private async Task RunSessionAsync(Socket socket, CancellationToken cancellationToken)
    {
        await Task.Yield();
        using var session = new Session(socket);
        try
        {
            await ConverseAsync(session, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or EndOfStreamException)
        {
            // 用戶端斷線或伺服器關閉時的正常結束
        }
        catch (Exception ex)
        {
            lock (_lock)
            {
                _failure ??= ex;
            }
        }
    }

    private async Task ConverseAsync(Session session, CancellationToken cancellationToken)
    {
        if (await ReplyAsync(session, SmtpStage.Greeting, null, [$"220 {ServerName} ESMTP MailDesk test server"], cancellationToken) != Outcome.Sent)
        {
            return;
        }

        while (true)
        {
            byte[]? line = await session.Reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return;
            }

            string text = ProtocolText.Decode(line);
            int space = text.IndexOf(' ', StringComparison.Ordinal);
            string verb = (space < 0 ? text : text[..space]).ToUpperInvariant();
            string argument = space < 0 ? string.Empty : text[(space + 1)..];
            Outcome outcome = Outcome.Sent;
            switch (verb)
            {
                case "EHLO":
                    outcome = await ReplyAsync(session, SmtpStage.Ehlo, null, EhloReply(), cancellationToken);
                    break;
                case "HELO":
                    outcome = await ReplyAsync(session, SmtpStage.Ehlo, null, [$"250 {ServerName}"], cancellationToken);
                    break;
                case "AUTH":
                    outcome = await AuthenticateAsync(session, argument, cancellationToken);
                    break;
                case "MAIL":
                    outcome = await MailFromAsync(session, argument, cancellationToken);
                    break;
                case "RCPT":
                    outcome = await RecipientAsync(session, argument, cancellationToken);
                    break;
                case "DATA":
                    outcome = await DataAsync(session, cancellationToken);
                    break;
                case "RSET":
                    session.Reset();
                    await session.WriteAsync(["250 2.0.0 Ok"], cancellationToken);
                    break;
                case "NOOP":
                    await session.WriteAsync(["250 2.0.0 Ok"], cancellationToken);
                    break;
                case "QUIT":
                    await session.WriteAsync(["221 2.0.0 Bye"], cancellationToken);
                    return;
                default:
                    await session.WriteAsync(["502 5.5.2 Error: command not recognized"], cancellationToken);
                    break;
            }

            if (outcome == Outcome.Dropped)
            {
                return;
            }
        }
    }

    private List<string> EhloReply()
    {
        var keywords = new List<string> { ServerName };
        if (_options.MaxSize is long maxSize)
        {
            keywords.Add(string.Create(CultureInfo.InvariantCulture, $"SIZE {maxSize}"));
        }

        if (_options.EightBitMime)
        {
            keywords.Add("8BITMIME");
        }

        if (_options.Pipelining)
        {
            keywords.Add("PIPELINING");
        }

        if (_options.AuthMechanisms.Count > 0)
        {
            keywords.Add("AUTH " + string.Join(' ', _options.AuthMechanisms));
        }

        return [.. keywords.Select((keyword, i) => (i == keywords.Count - 1 ? "250 " : "250-") + keyword)];
    }

    private async Task<Outcome> AuthenticateAsync(Session session, string argument, CancellationToken cancellationToken)
    {
        string[] parts = argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        string mechanism = parts.Length > 0 ? parts[0].ToUpperInvariant() : string.Empty;
        string? initial = parts.Length > 1 ? parts[1] : null;
        if (!_options.AuthMechanisms.Contains(mechanism, StringComparer.OrdinalIgnoreCase))
        {
            await session.WriteAsync(["504 5.5.4 Unrecognized authentication type"], cancellationToken);
            return Outcome.Rejected;
        }

        // LOGIN 先問帳號再問密碼（挑戰是 "Username:" 與 "Password:" 的 base64），其他機制只有一個回應
        string? response = await ReadSaslResponseAsync(session, initial, mechanism == "LOGIN" ? "VXNlcm5hbWU6" : string.Empty, cancellationToken);
        string? loginUser = null;
        if (response is not null && mechanism == "LOGIN")
        {
            loginUser = response;
            string? password = await ReadSaslResponseAsync(session, null, "UGFzc3dvcmQ6", cancellationToken);
            response = password is null ? null : $"{loginUser}\0{password}";
        }

        if (response is null)
        {
            return session.IsClosed ? Outcome.Dropped : Outcome.Rejected;
        }

        string? user = mechanism switch
        {
            // authzid NUL authcid NUL passwd
            "PLAIN" => response.Split('\0') is [_, string authcid, _] ? authcid : null,
            "LOGIN" => loginUser,

            // user=帳號 ^A auth=Bearer 權杖 ^A ^A
            _ => response.Split('\u0001').FirstOrDefault(p => p.StartsWith("user=", StringComparison.Ordinal))?["user=".Length..],
        };
        if (user is null)
        {
            await session.WriteAsync(["501 5.5.2 Invalid authentication response"], cancellationToken);
            return Outcome.Rejected;
        }

        Outcome outcome = await ReplyAsync(session, SmtpStage.Auth, null, ["235 2.7.0 Authentication successful"], cancellationToken);
        if (outcome == Outcome.Sent)
        {
            session.AuthenticationMechanism = mechanism;
            session.AuthenticatedUser = user;
            session.AuthenticationResponse = response;
        }

        return outcome;
    }

    /// <summary>
    /// 取得一個 SASL 回應並解碼；沒有初始回應時先送出挑戰。回傳 <see langword="null"/> 表示用戶端斷線，
    /// 或用戶端取消、內容無法解碼（此時已回覆錯誤）。
    /// </summary>
    private static async Task<string?> ReadSaslResponseAsync(Session session, string? initial, string challenge, CancellationToken cancellationToken)
    {
        string? response = initial;
        if (response is null)
        {
            await session.WriteAsync([$"334 {challenge}"], cancellationToken);
            byte[]? line = await session.Reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                session.Close();
                return null;
            }

            response = ProtocolText.Decode(line);
        }

        if (response == "*")
        {
            await session.WriteAsync(["501 5.7.0 Authentication cancelled"], cancellationToken);
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(response));
        }
        catch (FormatException)
        {
            await session.WriteAsync(["501 5.5.2 Cannot decode response"], cancellationToken);
            return null;
        }
    }

    private async Task<Outcome> MailFromAsync(Session session, string argument, CancellationToken cancellationToken)
    {
        string? address = ParsePath(argument, "FROM:");
        if (address is null)
        {
            await session.WriteAsync(["501 5.5.4 Syntax: MAIL FROM:<address>"], cancellationToken);
            return Outcome.Rejected;
        }

        session.Reset();
        Outcome outcome = await ReplyAsync(session, SmtpStage.MailFrom, null, ["250 2.1.0 Ok"], cancellationToken);
        if (outcome == Outcome.Sent)
        {
            session.EnvelopeFrom = address;
        }

        return outcome;
    }

    private async Task<Outcome> RecipientAsync(Session session, string argument, CancellationToken cancellationToken)
    {
        string? address = ParsePath(argument, "TO:");
        if (session.EnvelopeFrom is null || address is null)
        {
            await session.WriteAsync([address is null ? "501 5.5.4 Syntax: RCPT TO:<address>" : "503 5.5.1 Error: need MAIL command"], cancellationToken);
            return Outcome.Rejected;
        }

        Outcome outcome = await ReplyAsync(session, SmtpStage.RcptTo, address, ["250 2.1.5 Ok"], cancellationToken);
        if (outcome == Outcome.Sent)
        {
            session.Recipients.Add(address);
        }

        return outcome;
    }

    private async Task<Outcome> DataAsync(Session session, CancellationToken cancellationToken)
    {
        if (session.EnvelopeFrom is null || session.Recipients.Count == 0)
        {
            await session.WriteAsync(["554 5.5.1 Error: no valid recipients"], cancellationToken);
            return Outcome.Rejected;
        }

        Outcome outcome = await ReplyAsync(session, SmtpStage.Data, null, ["354 End data with <CR><LF>.<CR><LF>"], cancellationToken);
        if (outcome != Outcome.Sent)
        {
            return outcome;
        }

        long? dropAfter;
        lock (_lock)
        {
            dropAfter = _dropInBodyAfter;
        }

        using var data = new MemoryStream();
        long received = 0;
        while (true)
        {
            byte[]? line = await session.Reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return Outcome.Dropped;
            }

            received += line.Length;
            if (line[^1] == '\n' && ProtocolText.Decode(line) == ".")
            {
                break;
            }

            if (received >= dropAfter)
            {
                Drop(session, SmtpStage.Body);
                return Outcome.Dropped;
            }

            // 以點開頭的行在傳送時多加了一個點，保存時還原
            int skip = line.Length > 1 && line[0] == '.' ? 1 : 0;
            data.Write(line.AsSpan(skip));
        }

        Decision decision = Decide(SmtpStage.EndOfData, null);
        SmtpMessageOutcome messageOutcome = decision.Drop ? SmtpMessageOutcome.Dropped
            : decision.Rejection is not null ? SmtpMessageOutcome.Rejected
            : SmtpMessageOutcome.Accepted;
        var message = new ReceivedSmtpMessage(
            session.EnvelopeFrom,
            [.. session.Recipients],
            data.ToArray(),
            session.AuthenticationMechanism,
            session.AuthenticatedUser,
            messageOutcome)
        {
            AuthenticationResponse = session.AuthenticationResponse,
        };
        int number;
        lock (_lock)
        {
            _messages.Add(message);
            number = _messages.Count;
        }

        _messageReceived.TrySetResult(message);
        session.Reset();
        string queued = string.Create(CultureInfo.InvariantCulture, $"250 2.0.0 Ok: queued as MD{number:D6}");
        return await ApplyAsync(session, SmtpStage.EndOfData, decision, [queued], cancellationToken);
    }

    private static string? ParsePath(string argument, string keyword)
    {
        if (!argument.StartsWith(keyword, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int open = argument.IndexOf('<', StringComparison.Ordinal);
        int close = open < 0 ? -1 : argument.IndexOf('>', open);
        return close < 0 ? null : argument[(open + 1)..close];
    }

    private Task<Outcome> ReplyAsync(Session session, SmtpStage stage, string? recipient, IReadOnlyList<string> success, CancellationToken cancellationToken) =>
        ApplyAsync(session, stage, Decide(stage, recipient), success, cancellationToken);

    private Decision Decide(SmtpStage stage, string? recipient)
    {
        lock (_lock)
        {
            string? rejection = _rejections.GetValueOrDefault(stage);
            if (recipient is not null && _recipientRejections.TryGetValue(recipient, out string? recipientRejection))
            {
                rejection = recipientRejection;
            }

            return new Decision(_drops.Contains(stage), _delays.GetValueOrDefault(stage), rejection);
        }
    }

    private async Task<Outcome> ApplyAsync(Session session, SmtpStage stage, Decision decision, IReadOnlyList<string> success, CancellationToken cancellationToken)
    {
        if (decision.Delay > TimeSpan.Zero)
        {
            await Task.Delay(decision.Delay, cancellationToken);
        }

        if (decision.Drop)
        {
            Drop(session, stage);
            return Outcome.Dropped;
        }

        if (decision.Rejection is not null)
        {
            await session.WriteAsync([decision.Rejection], cancellationToken);

            // 歡迎訊息被拒絕時伺服器不再提供服務
            if (stage == SmtpStage.Greeting)
            {
                session.Close();
            }

            return Outcome.Rejected;
        }

        await session.WriteAsync(success, cancellationToken);
        return Outcome.Sent;
    }

    /// <summary>先關閉 socket 再發出訊號，等待訊號的測試看到的一定是已經斷線的狀態。</summary>
    private void Drop(Session session, SmtpStage stage)
    {
        session.Close();
        lock (_lock)
        {
            _dropped.Add(stage);
        }

        _connectionDropped.TrySetResult(stage);
    }

    private enum Outcome
    {
        Sent,
        Rejected,
        Dropped,
    }

    private sealed record Decision(bool Drop, TimeSpan Delay, string? Rejection);

    private sealed class Session : IDisposable
    {
        private readonly Socket _socket;
        private readonly NetworkStream _stream;

        public Session(Socket socket)
        {
            _socket = socket;
            _stream = new NetworkStream(socket, ownsSocket: false);
            Reader = new ProtocolReader(_stream);
        }

        public ProtocolReader Reader { get; }

        public bool IsClosed { get; private set; }

        public string? EnvelopeFrom { get; set; }

        public List<string> Recipients { get; } = [];

        public string? AuthenticationMechanism { get; set; }

        public string? AuthenticatedUser { get; set; }

        public string? AuthenticationResponse { get; set; }

        public void Reset()
        {
            EnvelopeFrom = null;
            Recipients.Clear();
        }

        public async Task WriteAsync(IReadOnlyList<string> lines, CancellationToken cancellationToken)
        {
            var reply = new StringBuilder();
            foreach (string line in lines)
            {
                reply.Append(line).Append("\r\n");
            }

            await _stream.WriteAsync(ProtocolText.Encode(reply.ToString()), cancellationToken);
        }

        public void Close()
        {
            if (IsClosed)
            {
                return;
            }

            IsClosed = true;
            try
            {
                _socket.Shutdown(SocketShutdown.Both);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // 用戶端可能已經先關閉
            }

            _socket.Dispose();
        }

        public void Dispose()
        {
            Close();
            _stream.Dispose();
        }
    }
}
