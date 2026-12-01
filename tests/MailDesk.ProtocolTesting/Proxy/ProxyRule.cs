namespace MailDesk.ProtocolTesting.Proxy;

/// <summary>
/// 一條故障注入規則：用戶端送出的命令符合條件時，對它執行 <see cref="ProxyAction"/>。
/// 比對的對象是不含 IMAP tag 的命令文字，例如 <c>UID MOVE 3 Trash</c>；SMTP 則是整行命令，
/// 郵件內容結尾的單獨一個 <c>.</c> 也視為一個可比對的命令。
/// </summary>
public sealed class ProxyRule
{
    private readonly Func<string, bool> _predicate;
    private readonly TaskCompletionSource<ProxyRuleFiring> _fired = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _fireCount;

    /// <summary>以命令名稱比對：命令文字以這些字開頭（不分大小寫，後面接空白或結束），例如 <c>UID MOVE</c>、<c>APPEND</c>、<c>EXPUNGE</c>。</summary>
    public ProxyRule(string commandName, ProxyAction action)
        : this(CommandNamed(commandName), action)
    {
    }

    /// <summary>以自訂條件比對命令文字。</summary>
    public ProxyRule(Func<string, bool> predicate, ProxyAction action)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(action);
        _predicate = predicate;
        Action = action;
    }

    public ProxyAction Action { get; }

    /// <summary>第幾次符合條件時觸發，從 1 起算；預設為第一次。</summary>
    public int Occurrence { get; init; } = 1;

    /// <summary>為 <see langword="true"/> 時，達到 <see cref="Occurrence"/> 之後每次符合都觸發；否則只觸發一次。</summary>
    public bool Repeat { get; init; }

    /// <summary>只作用在指定編號的連線（依接受順序從 1 起算）；<see langword="null"/> 表示任何連線。</summary>
    public int? ConnectionId { get; init; }

    /// <summary>
    /// 規則第一次生效時完成。斷線類動作在兩端都關閉之後完成，延遲與停滯類動作在開始延遲或停滯時完成，
    /// 因此測試可以等待這個訊號，再去檢查伺服器狀態或取消用戶端的操作。
    /// </summary>
    public Task<ProxyRuleFiring> Fired => _fired.Task;

    public int FireCount => Volatile.Read(ref _fireCount);

    internal int MatchCount { get; set; }

    internal bool Matches(int connectionId, string command) =>
        (ConnectionId is null || ConnectionId == connectionId) && _predicate(command);

    internal void OnFired(ProxyRuleFiring firing)
    {
        Interlocked.Increment(ref _fireCount);
        _fired.TrySetResult(firing);
    }

    private static Func<string, bool> CommandNamed(string commandName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandName);
        string name = commandName.Trim();
        return command =>
            command.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            && (command.Length == name.Length || command[name.Length] == ' ');
    }
}

/// <summary>規則生效的連線與觸發它的命令文字（不含 tag）。</summary>
public sealed record ProxyRuleFiring(int ConnectionId, string Command);
