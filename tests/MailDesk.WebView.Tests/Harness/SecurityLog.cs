using System.Collections.Concurrent;

namespace MailDesk.WebView.Tests.Harness;

public enum SecurityEventKind
{
    Request,
    Navigation,
    FrameNavigation,
    NewWindow,
    Download,
    Permission,
    ExternalUriScheme,
    BasicAuthentication,
}

public enum Decision
{
    /// <summary>由主機從應用程式自己的資產或該封郵件的內嵌資源回應。</summary>
    ServedLocally,

    /// <summary>主機明確允許的遠端資源，由主機代為取得，不帶 Cookie 與來源資訊。</summary>
    ProxiedRemote,

    /// <summary>政策拒絕。</summary>
    Denied,

    /// <summary>只在測試關閉請求層政策時出現：請求交給瀏覽器自己的網路堆疊。</summary>
    PassedThrough,

    /// <summary>主機自己發起或預期中的動作（例如主機載入受信任頁面）。</summary>
    Allowed,
}

public sealed record SecurityEvent(
    SecurityEventKind Kind,
    string Uri,
    string? ResourceContext,
    string? Method,
    Decision Decision,
    string Reason);

/// <summary>主機看到的每一個請求與每一個被攔截的瀏覽器事件，依發生順序記錄。</summary>
public sealed class SecurityLog
{
    private readonly ConcurrentQueue<SecurityEvent> _events = new();

    public void Add(SecurityEvent entry) => _events.Enqueue(entry);

    public IReadOnlyList<SecurityEvent> Snapshot() => [.. _events];

    public void Clear() => _events.Clear();
}
