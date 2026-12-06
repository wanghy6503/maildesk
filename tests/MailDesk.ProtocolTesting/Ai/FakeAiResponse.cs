using System.Text;

namespace MailDesk.ProtocolTesting.Ai;

/// <summary>回應本文的分界方式。</summary>
public enum FakeAiBodyFraming
{
    /// <summary><c>Transfer-Encoding: chunked</c>：每個片段是一個 HTTP 區塊。切斷時用戶端讀到「回應提前結束」的錯誤。</summary>
    Chunked,

    /// <summary><c>Content-Length</c> 宣告完整本文的長度。切斷時用戶端同樣讀到提前結束的錯誤。</summary>
    ContentLength,

    /// <summary>不宣告長度，以關閉連線表示本文結束。切斷時用戶端看到的是正常的結束，只能從內容判斷不完整。</summary>
    CloseDelimited,
}

/// <summary>回應本文的一個片段：先等待 <see cref="Gate"/> 與 <see cref="Delay"/>，再立即寫出這些位元組。</summary>
/// <param name="Bytes">要寫出的位元組；空的片段只用來等待。</param>
public sealed record FakeAiSegment(ReadOnlyMemory<byte> Bytes)
{
    /// <summary>寫出之前等待的時間。</summary>
    public TimeSpan Delay { get; init; }

    /// <summary>設定時，寫出之前等它完成（例如測試在收到前面的事件之後才放行）；伺服器停止時放棄等待並關閉連線。</summary>
    public Task? Gate { get; init; }
}

/// <summary>
/// 假伺服器對一個請求的回應：狀態碼、標頭、分段的本文、分界方式，以及在任意位元組切斷連線。
/// 以 <c>with</c> 修改工廠方法建立的回應，例如 <c>FakeAiResponse.EventStream(...).SplitEvery(1) with { DisconnectAfterBytes = 10 }</c>。
/// </summary>
public sealed record FakeAiResponse
{
    /// <summary>HTTP 狀態碼。</summary>
    public int Status { get; init; } = 200;

    /// <summary><c>Content-Type</c>；<see langword="null"/> 時不送出。</summary>
    public string? ContentType { get; init; }

    /// <summary>額外的回應標頭（例如 <c>Location</c>、<c>Retry-After</c>）。</summary>
    public IReadOnlyList<(string Name, string Value)> Headers { get; init; } = [];

    /// <summary>本文的片段，依序寫出；每個片段之前可以等待。</summary>
    public IReadOnlyList<FakeAiSegment> Segments { get; init; } = [];

    /// <summary>本文的分界方式。</summary>
    public FakeAiBodyFraming Framing { get; init; } = FakeAiBodyFraming.Chunked;

    /// <summary>
    /// 設定時，本文只送出這麼多位元組（不含分界的額外位元組）就關閉連線，不送出其餘的內容與 chunked 的結尾區塊。
    /// 切斷發生在要送出下一個位元組的時候（或本文結束時），所以下一個片段的 <see cref="FakeAiSegment.Gate"/> 會先等待：
    /// 測試可以在用戶端讀到前面的事件之後才放行切斷。0 表示送出標頭之後就切斷；等於本文長度表示內容完整但分界沒有結束；
    /// 大於本文長度時不切斷。
    /// </summary>
    public int? DisconnectAfterBytes { get; init; }

    /// <summary>
    /// 切斷時以 TCP RST 重設連線，而不是正常關閉。重設可能讓用戶端還沒讀取的資料被丟棄，
    /// 所以要確認之前的事件已經送達時，以片段的 <see cref="FakeAiSegment.Gate"/> 等用戶端讀到它們再放行。
    /// </summary>
    public bool ResetOnDisconnect { get; init; }

    /// <summary>設定時，送出狀態列之前等它完成（例如測試等待第一個事件的逾時）。</summary>
    public Task? Hold { get; init; }

    /// <summary>完整的本文（全部片段依序相接）。</summary>
    public byte[] Body => [.. Segments.SelectMany(segment => segment.Bytes.ToArray())];

    /// <summary>以 <c>Content-Length</c> 送出的 JSON 本文。</summary>
    public static FakeAiResponse Json(string json, int status = 200) => new()
    {
        Status = status,
        ContentType = "application/json",
        Framing = FakeAiBodyFraming.ContentLength,
        Segments = [new FakeAiSegment(Encoding.UTF8.GetBytes(json))],
    };

    /// <summary>
    /// OpenAI 形式的錯誤本文 <c>{"error": {"message", "type", "code"}}</c>；<paramref name="type"/> 或 <paramref name="code"/>
    /// 為 <see langword="null"/> 時本文中是 <c>null</c>。
    /// </summary>
    public static FakeAiResponse Error(int status, string? type, string? code = null, string message = "Rejected by the fake server.") =>
        Json(OpenAiPayloads.Error(type, code, message), status);

    /// <summary>沒有本文的回應。</summary>
    public static FakeAiResponse Empty(int status) => new() { Status = status, Framing = FakeAiBodyFraming.ContentLength };

    /// <summary>轉址到 <paramref name="location"/>（絕對或相對網址）。</summary>
    public static FakeAiResponse Redirect(int status, string location) => Empty(status) with { Headers = [("Location", location)] };

    /// <summary>
    /// <c>text/event-stream</c> 的本文：每個 <paramref name="data"/> 寫成一個事件 <c>data: …\n\n</c>（多行的資料寫成多行 <c>data:</c>）。
    /// 結尾的 <c>[DONE]</c> 要自己加入（<see cref="OpenAiPayloads.Done"/>），以便測試沒有它的情形。全部內容是一個片段。
    /// </summary>
    public static FakeAiResponse EventStream(params string[] data)
    {
        var text = new StringBuilder();
        foreach (string item in data)
        {
            foreach (string line in item.Split('\n'))
            {
                text.Append("data: ").Append(line).Append('\n');
            }

            text.Append('\n');
        }

        return RawEventStream(text.ToString());
    }

    /// <summary>原樣送出的 <c>text/event-stream</c> 本文（自行控制換行、註解與欄位）。全部內容是一個片段。</summary>
    public static FakeAiResponse RawEventStream(string text) => new()
    {
        ContentType = "text/event-stream",
        Segments = [new FakeAiSegment(Encoding.UTF8.GetBytes(text))],
    };

    /// <summary>把本文重新切成每段 <paramref name="size"/> 個位元組（最後一段可能較短）；原本片段的等待不保留。</summary>
    public FakeAiResponse SplitEvery(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        byte[] body = Body;
        List<FakeAiSegment> segments = [];
        for (int offset = 0; offset < body.Length; offset += size)
        {
            segments.Add(new FakeAiSegment(body.AsMemory(offset, Math.Min(size, body.Length - offset))));
        }

        return this with { Segments = segments };
    }

    /// <summary>把本文在指定的位元組位置切開（位置遞增、介於 0 與本文長度之間）；原本片段的等待不保留。</summary>
    public FakeAiResponse SplitAt(params int[] offsets)
    {
        byte[] body = Body;
        List<FakeAiSegment> segments = [];
        int start = 0;
        foreach (int offset in offsets.Append(body.Length))
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(offset, start);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, body.Length);
            segments.Add(new FakeAiSegment(body.AsMemory(start, offset - start)));
            start = offset;
        }

        return this with { Segments = segments };
    }

    /// <summary>在本文最後加上一個等待 <paramref name="gate"/> 的空片段：內容都送出之後，連線保持開啟直到放行或伺服器停止。</summary>
    public FakeAiResponse ThenWaitFor(Task gate) => this with { Segments = [.. Segments, new FakeAiSegment(ReadOnlyMemory<byte>.Empty) { Gate = gate }] };
}
