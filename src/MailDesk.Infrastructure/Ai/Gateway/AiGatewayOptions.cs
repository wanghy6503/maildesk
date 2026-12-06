namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>
/// 閘道的時間與數量限制。預設值是產品的行為；測試以較短的時間注入，不需要真的等待。
/// </summary>
public sealed record AiGatewayOptions
{
    /// <summary>產品的預設值。</summary>
    public static AiGatewayOptions Default { get; } = new();

    /// <summary>送出到第一個事件（遠端端點）。</summary>
    public TimeSpan FirstEventTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>送出到第一個事件（本機端點：模型可能正在載入）。</summary>
    public TimeSpan LocalFirstEventTimeout { get; init; } = TimeSpan.FromSeconds(180);

    /// <summary>串流中兩個事件的間隔。</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>一次互動呼叫的整體時間。</summary>
    public TimeSpan InteractiveTotalTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>一次背景呼叫的整體時間。</summary>
    public TimeSpan BackgroundTotalTimeout { get; init; } = TimeSpan.FromMinutes(20);

    /// <summary>列出模型的整體時間。</summary>
    public TimeSpan ModelListTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>伺服器沒有指示等待時間時，兩次重試前的等待；長度就是最多的重試次數。</summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8)];

    /// <summary>伺服器指示的等待時間超過它時不重試，失敗的原因帶上可以再試的時間。</summary>
    public TimeSpan MaxRetryAfter { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>每個遠端供應者同時執行的互動呼叫。</summary>
    public int RemoteInteractiveConcurrency { get; init; } = 2;

    /// <summary>每個遠端供應者同時執行的背景呼叫。</summary>
    public int RemoteBackgroundConcurrency { get; init; } = 1;

    /// <summary>全部本機供應者合計同時執行的呼叫（互動與背景合計）。</summary>
    public int LocalConcurrency { get; init; } = 1;

    /// <summary>結束的任務保留的天數。</summary>
    public TimeSpan TaskRetention { get; init; } = TimeSpan.FromDays(30);

    /// <summary>最多保留的結束任務數（最近的）。</summary>
    public int TaskRetentionCount { get; init; } = 1000;

    /// <summary>用量紀錄保留的時間；預算只需要本月，保留較久讓設定畫面可以顯示近期的用量。</summary>
    public TimeSpan UsageRetention { get; init; } = TimeSpan.FromDays(90);

    /// <summary>定期清理任務與用量的間隔。</summary>
    public TimeSpan MaintenanceInterval { get; init; } = TimeSpan.FromHours(12);

    /// <summary>連線測試的輸出上限（不超過模型設定檔的上限）。</summary>
    public int ConnectionTestMaxOutputTokens { get; init; } = 1024;
}
