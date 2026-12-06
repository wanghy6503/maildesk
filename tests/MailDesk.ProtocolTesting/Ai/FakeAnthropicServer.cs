namespace MailDesk.ProtocolTesting.Ai;

/// <summary>
/// 可以編寫行為的 Anthropic Messages API 假伺服器：與 <see cref="FakeOpenAiServer"/> 共用同一個只綁定 <c>127.0.0.1</c> 隨機連接埠的最小 HTTP 伺服器，
/// 讓 Anthropic 配接器的測試不連到任何真實的服務。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description><see cref="BaseAddress"/> 是伺服器的根（<c>http://127.0.0.1:{連接埠}</c>），作為 Anthropic 連線的基底；SDK 在後面加上 <see cref="MessagesPath"/> 與 <see cref="ModelsPath"/>。
/// 路徑比對不含查詢字串（beta 端點的 <c>?beta=true</c> 也對應到 <see cref="MessagesPath"/>）。</description></item>
/// <item><description>回應以路徑編寫（<see cref="Enqueue"/> 依序各用一次，之後用 <see cref="SetDefault"/>）；兩者都沒有時回應 404 與 Anthropic 形式的錯誤。
/// 事件序列、錯誤本文與模型清單以 <see cref="AnthropicPayloads"/> 產生，切割、延遲、切斷、狀態碼與標頭以 <see cref="FakeAiResponse"/> 指定。</description></item>
/// <item><description>每個請求（方法、路徑、標頭與完整的本文）記錄到 <see cref="Requests"/>；<see cref="ConnectionCount"/> 證明某個伺服器從未被連線（例如轉址的目標）。</description></item>
/// </list>
/// </remarks>
public sealed class FakeAnthropicServer : IAsyncDisposable
{
    /// <summary>Messages API 的路徑。</summary>
    public const string MessagesPath = "/v1/messages";

    /// <summary>Models API 的路徑。</summary>
    public const string ModelsPath = "/v1/models";

    private readonly FakeOpenAiServer _server = new();

    public FakeAnthropicServer()
    {
        BaseAddress = _server.Url(string.Empty);
        FakeAiResponse notFound = AnthropicPayloads.ErrorResponse(404, "not_found_error", "No response is scripted for this path.");
        _server.SetDefault(MessagesPath, notFound);
        _server.SetDefault(ModelsPath, notFound);
    }

    /// <summary>綁定的連接埠。</summary>
    public int Port => _server.Port;

    /// <summary>伺服器的根 <c>http://127.0.0.1:{連接埠}</c>，作為 Anthropic 連線的基底網址。</summary>
    public Uri BaseAddress { get; }

    /// <summary>接受過的連線數（含沒有送出完整請求的連線）。</summary>
    public int ConnectionCount => _server.ConnectionCount;

    /// <summary>收到的請求，依到達的順序。</summary>
    public IReadOnlyList<FakeAiRequest> Requests => _server.Requests;

    /// <summary>這個伺服器上的路徑的完整網址。</summary>
    public Uri Url(string path) => _server.Url(path);

    /// <summary>對 <paramref name="path"/> 的下一個請求以 <paramref name="response"/> 回應（只用一次，依加入的順序）。</summary>
    public void Enqueue(string path, FakeAiResponse response) => _server.Enqueue(path, response);

    /// <summary><paramref name="path"/> 沒有排定的回應時使用 <paramref name="response"/>（每次都用）。</summary>
    public void SetDefault(string path, FakeAiResponse response) => _server.SetDefault(path, response);

    public ValueTask DisposeAsync() => _server.DisposeAsync();
}
