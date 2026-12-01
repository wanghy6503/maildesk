namespace MailDesk.ProtocolTesting.Proxy;

/// <summary>
/// 規則命中時代理要做的事。動作分成兩類：作用在命令送達伺服器之前，或作用在伺服器的回覆送回用戶端之前。
/// </summary>
public sealed class ProxyAction
{
    private ProxyAction(bool beforeCommand, ProxyEffect effect, int replyLines, TimeSpan delay, string description)
    {
        BeforeCommand = beforeCommand;
        Effect = effect;
        ReplyLines = replyLines;
        Delay = delay;
        _description = description;
    }

    private readonly string _description;

    /// <summary>命令送到伺服器之前就斷線：伺服器完全沒看到這個命令。</summary>
    public static ProxyAction CutBeforeCommand { get; } = new(true, ProxyEffect.Cut, 0, TimeSpan.Zero, "cut before command");

    /// <summary>
    /// 命令照常送達，代理扣住伺服器的整個回覆，等伺服器回覆完畢（IMAP 的 tagged 回應或續行請求、SMTP 的最後一行）
    /// 才斷線。伺服器確實做完了，用戶端卻什麼都沒收到。
    /// </summary>
    public static ProxyAction CutBeforeReply { get; } = new(false, ProxyEffect.Cut, 0, TimeSpan.Zero, "cut before reply");

    /// <summary>命令送到伺服器之前就停止轉送：伺服器沒看到這個命令，連線保持開啟，但兩個方向都不再轉送任何資料。</summary>
    public static ProxyAction StallBeforeCommand { get; } = new(true, ProxyEffect.Stall, 0, TimeSpan.Zero, "stall before command");

    /// <summary>命令照常送達，從伺服器回覆的第一行起停止轉送：連線保持開啟，但兩個方向都不再轉送任何資料。</summary>
    public static ProxyAction StallBeforeReply { get; } = new(false, ProxyEffect.Stall, 0, TimeSpan.Zero, "stall before reply");

    internal bool BeforeCommand { get; }

    internal ProxyEffect Effect { get; }

    internal int ReplyLines { get; }

    internal TimeSpan Delay { get; }

    /// <summary>
    /// 轉送伺服器回覆的前 <paramref name="lines"/> 行後斷線；回覆不足這麼多行時，轉送完整回覆後斷線。
    /// IMAP 的一行指一個完整的回應，包含其中的 literal。
    /// </summary>
    public static ProxyAction CutAfterReplyLines(int lines)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lines);
        return new(false, ProxyEffect.Cut, lines, TimeSpan.Zero, $"cut after {lines} reply line(s)");
    }

    /// <summary>
    /// 轉送伺服器回覆的前 <paramref name="lines"/> 行後停止轉送：連線保持開啟，但兩個方向都不再轉送任何資料。
    /// 回覆不足這麼多行時，轉送完整回覆後停止。例如對 IDLE 設為 1：用戶端收到「+ idling」進入 IDLE，
    /// 之後伺服器的通知與用戶端的 DONE 都不再送達，用來演練「IDLE 中連線悄悄失效」。
    /// </summary>
    public static ProxyAction StallAfterReplyLines(int lines)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lines);
        return new(false, ProxyEffect.Stall, lines, TimeSpan.Zero, $"stall after {lines} reply line(s)");
    }

    /// <summary>延遲指定的時間後才把命令送到伺服器。</summary>
    public static ProxyAction DelayCommand(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        return new(true, ProxyEffect.Delay, 0, delay, $"delay command by {delay}");
    }

    /// <summary>伺服器回覆的第一行到達後，延遲指定的時間才開始轉送給用戶端。</summary>
    public static ProxyAction DelayReply(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        return new(false, ProxyEffect.Delay, 0, delay, $"delay reply by {delay}");
    }

    public override string ToString() => _description;
}

internal enum ProxyEffect
{
    Cut,
    Delay,
    Stall,
}
