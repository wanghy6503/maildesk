using System.Net.Sockets;
using MailDesk.ProtocolTesting.Net;

namespace MailDesk.ProtocolTesting.Proxy;

/// <summary>
/// 代理中的一條連線：兩個方向各有一個轉送迴圈，依協定切分命令與回覆，並在規則命中時注入故障。
/// </summary>
/// <remarks>
/// 兩個迴圈之間共享的狀態（回覆閘門、續行模式、SMTP 回覆計數）都在把命令轉送出去「之前」設定好，
/// 伺服器的回覆也在狀態更新「之後」才轉送給用戶端。用戶端必須先收到回覆才會送出下一個命令，
/// 因此兩個迴圈看到的狀態永遠一致，不需要依賴時間差。
/// </remarks>
internal sealed class ProxyConnection : IDisposable
{
    private readonly FaultProxy _proxy;
    private readonly Socket _client;
    private readonly Socket _server;
    private readonly NetworkStream _clientStream;
    private readonly NetworkStream _serverStream;
    private readonly CancellationTokenSource _closed = new();
    private readonly Lock _lock = new();

    private ReplyGate? _gate;
    private bool _stalled;

    // IMAP：IDLE 與 AUTHENTICATE 之後，用戶端送出的行在 tagged 回應之前都不是新命令
    private string? _continuationTag;
    private bool _maskContinuation;

    // IMAP：用戶端送出同步 literal 的標記後，等待伺服器以「+」同意（true）或以 tagged 回應拒絕（false）
    private (string Tag, TaskCompletionSource<bool> Decision)? _literalDecision;

    // SMTP：歡迎訊息是第 0 個回覆，之後每個請求（命令、驗證回應、郵件內容）各對應一個回覆
    private long _requestsSent;
    private long _repliesSeen;
    private long _dataRequest = -1;
    private long _authRequest = -1;
    private bool _smtpBody;
    private bool _smtpAuth;

    public ProxyConnection(FaultProxy proxy, int id, Socket client, Socket server)
    {
        _proxy = proxy;
        Id = id;
        _client = client;
        _server = server;
        _clientStream = new NetworkStream(client, ownsSocket: false);
        _serverStream = new NetworkStream(server, ownsSocket: false);
    }

    public int Id { get; }

    public Task Completion { get; private set; } = Task.CompletedTask;

    public void Start()
    {
        CancellationToken token = _closed.Token;
        Task upstream = _proxy.Protocol == ProxyProtocol.Imap
            ? RunPumpAsync(() => PumpImapCommandsAsync(token))
            : RunPumpAsync(() => PumpSmtpCommandsAsync(token));
        Task downstream = _proxy.Protocol == ProxyProtocol.Imap
            ? RunPumpAsync(() => PumpImapRepliesAsync(token))
            : RunPumpAsync(() => PumpSmtpRepliesAsync(token));
        Completion = Task.WhenAll(upstream, downstream);
    }

    /// <summary>關閉兩端的 socket。用戶端看到的是對方關閉連線，伺服器那一端也一併拆除。</summary>
    public void Close()
    {
        lock (_lock)
        {
            if (_closed.IsCancellationRequested)
            {
                return;
            }

            _closed.Cancel();
        }

        CloseSocket(_client);
        CloseSocket(_server);
    }

    /// <summary>在兩個轉送迴圈都結束之後呼叫。</summary>
    public void Dispose()
    {
        Close();
        _clientStream.Dispose();
        _serverStream.Dispose();
        _closed.Dispose();
    }

    private static void CloseSocket(Socket socket)
    {
        try
        {
            socket.Shutdown(SocketShutdown.Both);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // 對方可能已經先關閉，關閉時的錯誤沒有意義
        }

        socket.Dispose();
    }

    private async Task RunPumpAsync(Func<Task> pump)
    {
        try
        {
            await Task.Run(pump);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or EndOfStreamException)
        {
            // 任一端斷線都會讓迴圈以這些例外結束，屬於正常的拆除流程
        }
        catch (Exception ex)
        {
            _proxy.ReportFailure(ex);
        }
        finally
        {
            Close();
        }
    }

    private async Task PumpImapCommandsAsync(CancellationToken cancellationToken)
    {
        var reader = new ProtocolReader(_clientStream);
        while (true)
        {
            byte[]? line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return;
            }

            string text = ProtocolText.Decode(line);
            bool continuation;
            bool masked;
            lock (_lock)
            {
                continuation = _continuationTag is not null;
                masked = _maskContinuation;
            }

            if (continuation)
            {
                RecordClientLine(TranscriptEntryKind.Line, masked ? ProxyTranscript.Mask : text, masked);
                await ForwardToServerAsync(line, cancellationToken);
                continue;
            }

            int space = text.IndexOf(' ', StringComparison.Ordinal);
            string tag = space < 0 ? text : text[..space];
            string command = space < 0 ? string.Empty : text[(space + 1)..];
            string shownCommand = MaskImapCommand(command);
            bool isLogin = IsImapCommand(command, "LOGIN");
            bool isAuthenticate = IsImapCommand(command, "AUTHENTICATE");
            _proxy.Transcript.Add(new TranscriptEntry(
                Id,
                TranscriptDirection.ClientToServer,
                TranscriptEntryKind.Command,
                space < 0 ? text : $"{tag} {shownCommand}",
                tag,
                shownCommand,
                isMasked: !ReferenceEquals(shownCommand, command)));

            ProxyRule? rule = _proxy.SelectRule(Id, command);
            var firing = new ProxyRuleFiring(Id, command);
            if (rule is not null && rule.Action.BeforeCommand && !await ApplyBeforeCommandAsync(rule, firing, cancellationToken))
            {
                return;
            }

            // 逐段轉送命令；遇到 literal 時原封不動轉送內容，literal 之後的行仍屬於同一個命令
            bool maskLiterals = isLogin || isAuthenticate;
            bool rejected = false;
            while (ProtocolText.TryGetLiteralLength(text, out long length, out bool synchronizing))
            {
                // 同步 literal 要等伺服器以「+」同意後用戶端才送出內容；伺服器也可能直接以 tagged 回應拒絕，
                // 這時命令就此結束，用戶端接著送出的是下一個命令，不能當成 literal 讀取
                TaskCompletionSource<bool>? decision = null;
                if (synchronizing)
                {
                    decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    lock (_lock)
                    {
                        _literalDecision = (tag, decision);
                    }
                }

                await ForwardToServerAsync(line, cancellationToken);
                if (decision is not null && !await decision.Task.WaitAsync(cancellationToken))
                {
                    rejected = true;
                    break;
                }

                byte[] payload = await reader.ReadExactAsync(length, cancellationToken);
                _proxy.Transcript.Add(new TranscriptEntry(
                    Id,
                    TranscriptDirection.ClientToServer,
                    TranscriptEntryKind.Literal,
                    $"<literal {payload.Length} bytes>",
                    isMasked: maskLiterals,
                    payload: maskLiterals ? null : payload));
                await ForwardToServerAsync(payload, cancellationToken);

                line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    return;
                }

                text = ProtocolText.Decode(line);
                RecordClientLine(TranscriptEntryKind.Line, isLogin ? ProxyTranscript.Mask : text, isLogin);
            }

            if (rejected)
            {
                continue;
            }

            lock (_lock)
            {
                if (rule is not null && !rule.Action.BeforeCommand)
                {
                    _gate = new ReplyGate(rule, firing, tag, 0);
                }

                if (IsImapCommand(command, "IDLE") || isAuthenticate)
                {
                    _continuationTag = tag;
                    _maskContinuation = isAuthenticate;
                }
            }

            await ForwardToServerAsync(line, cancellationToken);
        }
    }

    private async Task PumpImapRepliesAsync(CancellationToken cancellationToken)
    {
        var reader = new ProtocolReader(_serverStream);
        while (true)
        {
            byte[]? first = await reader.ReadLineAsync(cancellationToken);
            if (first is null)
            {
                return;
            }

            // 收齊一個完整的回應：首行、其中的 literal 與 literal 之後的續行
            string firstText = ProtocolText.Decode(first);
            string rewritten = _proxy.RewriteCapabilities(firstText);
            var segments = new List<Segment>
            {
                rewritten == firstText ? new Segment(first, firstText, false) : new Segment(ProtocolText.EncodeLine(rewritten), rewritten, false),
            };
            string text = firstText;
            while (ProtocolText.TryGetLiteralLength(text, out long length))
            {
                byte[] payload = await reader.ReadExactAsync(length, cancellationToken);
                segments.Add(new Segment(payload, $"<literal {payload.Length} bytes>", true));
                byte[]? next = await reader.ReadLineAsync(cancellationToken);
                if (next is null)
                {
                    break;
                }

                text = ProtocolText.Decode(next);
                segments.Add(new Segment(next, text, false));
            }

            bool continuation = firstText.StartsWith('+');
            int space = firstText.IndexOf(' ', StringComparison.Ordinal);
            string? tag = continuation || firstText.StartsWith('*') ? null : (space < 0 ? firstText : firstText[..space]);

            ReplyGate? gate;
            lock (_lock)
            {
                if (tag is not null && tag == _continuationTag)
                {
                    _continuationTag = null;
                    _maskContinuation = false;
                }

                if (_literalDecision is var (literalTag, decision) && (continuation || tag == literalTag))
                {
                    _literalDecision = null;
                    decision.TrySetResult(continuation);
                }

                gate = _gate;
            }

            bool replyEnd = continuation || (tag is not null && tag == gate?.Tag);
            if (gate is null)
            {
                await RelayToClientAsync(segments, cancellationToken);
            }
            else if (!await ApplyReplyGateAsync(gate, segments, replyEnd, cancellationToken))
            {
                return;
            }
        }
    }

    private async Task PumpSmtpCommandsAsync(CancellationToken cancellationToken)
    {
        var reader = new ProtocolReader(_clientStream);
        long bodyBytes = 0;
        using var body = new MemoryStream();
        while (true)
        {
            byte[]? line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return;
            }

            string text = ProtocolText.Decode(line);
            bool inBody;
            bool inAuth;
            lock (_lock)
            {
                inBody = _smtpBody;
                inAuth = _smtpAuth;
            }

            if (inBody && text != ".")
            {
                bodyBytes += line.Length;
                body.Write(line);
                await ForwardToServerAsync(line, cancellationToken);
                continue;
            }

            if (inBody)
            {
                _proxy.Transcript.Add(new TranscriptEntry(
                    Id,
                    TranscriptDirection.ClientToServer,
                    TranscriptEntryKind.Literal,
                    $"<literal {bodyBytes} bytes>",
                    payload: body.ToArray()));
                bodyBytes = 0;
                body.SetLength(0);
                lock (_lock)
                {
                    _smtpBody = false;
                }
            }
            else if (inAuth)
            {
                RecordClientLine(TranscriptEntryKind.Line, ProxyTranscript.Mask, masked: true);
                lock (_lock)
                {
                    _requestsSent++;
                }

                await ForwardToServerAsync(line, cancellationToken);
                continue;
            }

            string shown = MaskSmtpCommand(text);
            _proxy.Transcript.Add(new TranscriptEntry(
                Id,
                TranscriptDirection.ClientToServer,
                TranscriptEntryKind.Command,
                shown,
                command: shown,
                isMasked: !ReferenceEquals(shown, text)));

            ProxyRule? rule = _proxy.SelectRule(Id, text);
            var firing = new ProxyRuleFiring(Id, text);
            if (rule is not null && rule.Action.BeforeCommand && !await ApplyBeforeCommandAsync(rule, firing, cancellationToken))
            {
                return;
            }

            string verb = text.Split(' ', 2)[0].ToUpperInvariant();
            lock (_lock)
            {
                _requestsSent++;
                if (rule is not null && !rule.Action.BeforeCommand)
                {
                    _gate = new ReplyGate(rule, firing, null, _requestsSent);
                }

                if (verb == "DATA")
                {
                    _dataRequest = _requestsSent;
                }
                else if (verb == "AUTH")
                {
                    _smtpAuth = true;
                    _authRequest = _requestsSent;
                }
            }

            await ForwardToServerAsync(line, cancellationToken);

            // BDAT 的內容緊接在命令之後，長度由命令指定，內容不是以行為單位
            string[] parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (verb == "BDAT" && parts.Length > 1 && long.TryParse(parts[1], out long chunk))
            {
                byte[] payload = await reader.ReadExactAsync(chunk, cancellationToken);
                _proxy.Transcript.Add(new TranscriptEntry(
                    Id,
                    TranscriptDirection.ClientToServer,
                    TranscriptEntryKind.Literal,
                    $"<literal {payload.Length} bytes>",
                    payload: payload));
                await ForwardToServerAsync(payload, cancellationToken);
            }
        }
    }

    private async Task PumpSmtpRepliesAsync(CancellationToken cancellationToken)
    {
        var reader = new ProtocolReader(_serverStream);
        while (true)
        {
            byte[]? line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return;
            }

            string text = ProtocolText.Decode(line);

            // 多行回覆以「三位數字加連字號」接續，「三位數字加空白」或只有三位數字的行是最後一行
            bool final = text.Length < 4 || text[3] != '-';
            ReplyGate? gate;
            long replyIndex;
            lock (_lock)
            {
                replyIndex = _repliesSeen;
                if (final)
                {
                    _repliesSeen++;
                    if (replyIndex == _dataRequest)
                    {
                        _smtpBody = text.StartsWith("354", StringComparison.Ordinal);
                    }

                    if (_smtpAuth && replyIndex >= _authRequest && !text.StartsWith("334", StringComparison.Ordinal))
                    {
                        _smtpAuth = false;
                    }
                }

                gate = _gate is not null && _gate.SmtpReply == replyIndex ? _gate : null;
            }

            List<Segment> segments = [new Segment(line, text, false)];
            if (gate is null)
            {
                await RelayToClientAsync(segments, cancellationToken);
            }
            else if (!await ApplyReplyGateAsync(gate, segments, final, cancellationToken))
            {
                return;
            }
        }
    }

    /// <summary>在命令轉送之前執行規則；回傳 <see langword="false"/> 表示連線已被切斷。</summary>
    private async Task<bool> ApplyBeforeCommandAsync(ProxyRule rule, ProxyRuleFiring firing, CancellationToken cancellationToken)
    {
        switch (rule.Action.Effect)
        {
            case ProxyEffect.Cut:
                Close();
                rule.OnFired(firing);
                return false;
            case ProxyEffect.Delay:
                rule.OnFired(firing);
                await Task.Delay(rule.Action.Delay, cancellationToken);
                return true;
            default:
                lock (_lock)
                {
                    _stalled = true;
                }

                rule.OnFired(firing);
                return true;
        }
    }

    /// <summary>對規則命中命令的回覆執行動作；回傳 <see langword="false"/> 表示連線已被切斷。</summary>
    private async Task<bool> ApplyReplyGateAsync(ReplyGate gate, List<Segment> segments, bool replyEnd, CancellationToken cancellationToken)
    {
        ProxyAction action = gate.Rule.Action;
        switch (action.Effect)
        {
            case ProxyEffect.Delay:
                ClearGate(gate);
                gate.Rule.OnFired(gate.Firing);
                await Task.Delay(action.Delay, cancellationToken);
                await RelayToClientAsync(segments, cancellationToken);
                return true;
            case ProxyEffect.Stall:
                if (action.ReplyLines > 0)
                {
                    await RelayToClientAsync(segments, cancellationToken);
                    gate.Relayed++;
                    if (!replyEnd && gate.Relayed < action.ReplyLines)
                    {
                        return true;
                    }
                }

                lock (_lock)
                {
                    _stalled = true;
                    _gate = null;
                }

                gate.Rule.OnFired(gate.Firing);
                return true;
            default:
                if (action.ReplyLines > 0)
                {
                    await RelayToClientAsync(segments, cancellationToken);
                    gate.Relayed++;
                }

                if (replyEnd || (action.ReplyLines > 0 && gate.Relayed >= action.ReplyLines))
                {
                    Close();
                    gate.Rule.OnFired(gate.Firing);
                    return false;
                }

                return true;
        }
    }

    private void ClearGate(ReplyGate gate)
    {
        lock (_lock)
        {
            if (_gate == gate)
            {
                _gate = null;
            }
        }
    }

    private async Task ForwardToServerAsync(byte[] data, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_stalled)
            {
                return;
            }
        }

        await _serverStream.WriteAsync(data, cancellationToken);
    }

    private async Task RelayToClientAsync(List<Segment> segments, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_stalled)
            {
                return;
            }
        }

        foreach (Segment segment in segments)
        {
            _proxy.Transcript.Add(new TranscriptEntry(
                Id,
                TranscriptDirection.ServerToClient,
                segment.IsLiteral ? TranscriptEntryKind.Literal : TranscriptEntryKind.Line,
                segment.Text,
                payload: segment.IsLiteral ? segment.Bytes : null));
            await _clientStream.WriteAsync(segment.Bytes, cancellationToken);
        }
    }

    private void RecordClientLine(TranscriptEntryKind kind, string text, bool masked) =>
        _proxy.Transcript.Add(new TranscriptEntry(Id, TranscriptDirection.ClientToServer, kind, text, isMasked: masked));

    private static bool IsImapCommand(string command, string name) =>
        command.StartsWith(name, StringComparison.OrdinalIgnoreCase)
        && (command.Length == name.Length || command[name.Length] == ' ');

    /// <summary>遮蔽 LOGIN 的密碼與 AUTHENTICATE 的初始回應；沒有需要遮蔽的內容時回傳同一個字串。</summary>
    private static string MaskImapCommand(string command)
    {
        if (IsImapCommand(command, "AUTHENTICATE"))
        {
            string[] parts = command.Split(' ', 3);
            return parts.Length < 3 ? command : $"{parts[0]} {parts[1]} {ProxyTranscript.Mask}";
        }

        if (!IsImapCommand(command, "LOGIN") || command.Length <= "LOGIN ".Length)
        {
            return command;
        }

        // 使用者名稱可能是 atom 或 quoted string；名稱之後的內容都是密碼
        string arguments = command["LOGIN ".Length..];
        int userEnd;
        if (arguments.StartsWith('"'))
        {
            userEnd = 1;
            while (userEnd < arguments.Length && arguments[userEnd] != '"')
            {
                userEnd += arguments[userEnd] == '\\' ? 2 : 1;
            }

            userEnd = Math.Min(userEnd + 1, arguments.Length);
        }
        else
        {
            userEnd = arguments.IndexOf(' ', StringComparison.Ordinal);
            if (userEnd < 0)
            {
                return command;
            }
        }

        return userEnd >= arguments.Length
            ? command
            : $"{command[.."LOGIN ".Length]}{arguments[..userEnd]} {ProxyTranscript.Mask}";
    }

    /// <summary>遮蔽 SMTP AUTH 的初始回應；沒有需要遮蔽的內容時回傳同一個字串。</summary>
    private static string MaskSmtpCommand(string text)
    {
        if (!IsImapCommand(text, "AUTH"))
        {
            return text;
        }

        string[] parts = text.Split(' ', 3);
        return parts.Length < 3 ? text : $"{parts[0]} {parts[1]} {ProxyTranscript.Mask}";
    }

    private sealed record Segment(byte[] Bytes, string Text, bool IsLiteral);

    /// <summary>規則命中的命令正在等待回覆：IMAP 以 tag 辨識回覆結束，SMTP 以回覆序號辨識是哪一個回覆。</summary>
    private sealed class ReplyGate(ProxyRule rule, ProxyRuleFiring firing, string? tag, long smtpReply)
    {
        public ProxyRule Rule { get; } = rule;

        public ProxyRuleFiring Firing { get; } = firing;

        public string? Tag { get; } = tag;

        public long SmtpReply { get; } = smtpReply;

        public int Relayed { get; set; }
    }
}
