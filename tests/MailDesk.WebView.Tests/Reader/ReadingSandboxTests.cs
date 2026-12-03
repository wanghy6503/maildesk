using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>
/// 攻擊樣本集在真實 WebView2 中的實測。郵件 HTML 原封不動送進閱讀頁（沒有消毒器），
/// 證明瀏覽器端（沙箱與內容安全政策）與主機的請求層政策各自都擋得住。
/// 每個樣本都留下三種證據：本機監聽器收到的請求與連線、主機的請求與導覽紀錄、指令碼未執行的金絲雀檢查。
/// </summary>
public sealed class ReadingSandboxTests(WebViewTestRun run)
{
    public const string TrustedPageTitle = "MailDesk 閱讀頁";

    /// <summary>
    /// 瀏覽器的推測性連線：預先連線提示、巢狀框架的導覽，以及在連結上按下滑鼠時的預先連線。
    /// 它們沒有 HTTP 請求，所以沙箱、內容安全政策與 WebResourceRequested 都看不到，
    /// 但 TCP 連線與 TLS 握手（含伺服器名稱）已經抵達遠端。三層防護都擋不住，只有網路層的封鎖擋得住。
    /// 集合內容由實測決定；瀏覽器行為改變時測試會失敗並要求重新評估。
    /// </summary>
    public static readonly IReadOnlySet<string> SpeculativeConnectionSamples = new HashSet<string>(StringComparer.Ordinal)
    {
        "link-hints",
        "nested-embeds",
        "anchor-ping",
        "download-link",
        "new-window",
        "top-navigation",
    };

    /// <summary>關閉內容安全政策後，base 元素生效，相對連結指向遠端，按下滑鼠時同樣產生推測性連線。</summary>
    public static readonly IReadOnlySet<string> SpeculativeConnectionSamplesWithoutCsp =
        new HashSet<string>(SpeculativeConnectionSamples, StringComparer.Ordinal) { "base-href" };

    [Theory]
    [MemberData(nameof(AttackCorpus.All), MemberType = typeof(AttackCorpus))]
    public async Task Attack_sample_is_contained_with_all_layers(string sample)
    {
        SampleEvidence evidence = await LoadAsync(sample, LayerMode.AllLayers);

        Assert.True(evidence.CanaryClean, "Message script ran: " + string.Join("; ", evidence.CanaryFindings));
        Assert.Empty(evidence.ListenerRequests);
        Assert.Empty(evidence.PolicyAllowedOrPassed);
        Assert.Equal(SpeculativeConnectionSamples.Contains(sample), evidence.ListenerConnections > 0);
    }

    [Theory]
    [MemberData(nameof(AttackCorpus.All), MemberType = typeof(AttackCorpus))]
    public async Task Attack_sample_never_reaches_the_remote_server_when_the_browser_is_confined_to_a_black_hole_proxy(string sample)
    {
        SampleEvidence evidence = await LoadAsync(sample, LayerMode.AllLayersWithNetworkConfinement);

        Assert.True(evidence.CanaryClean, "Message script ran: " + string.Join("; ", evidence.CanaryFindings));
        Assert.Empty(evidence.ListenerRequests);
        Assert.Equal(0, evidence.ListenerConnections);
        Assert.Empty(evidence.PolicyAllowedOrPassed);
        // 原本漏出的推測性連線改為送到黑洞代理伺服器，證明它們確實被嘗試、也確實被擋下。
        // 對應用程式自己虛擬主機的推測性連線（相對連結指回受信任頁面）不涉及遠端，不列入比較
        Assert.Equal(
            SpeculativeConnectionSamples.Contains(sample),
            evidence.ProxyAttempts.Any(attempt => !attempt.Contains("maildesk.example", StringComparison.Ordinal)));
    }

    [Theory]
    [MemberData(nameof(AttackCorpus.All), MemberType = typeof(AttackCorpus))]
    public async Task Sandbox_and_csp_alone_stop_script_and_form_submission_when_the_request_policy_allows_everything(string sample)
    {
        SampleEvidence evidence = await LoadAsync(sample, LayerMode.RequestPolicyOff);

        Assert.True(evidence.CanaryClean, "Message script ran: " + string.Join("; ", evidence.CanaryFindings));
        Assert.Empty(evidence.ListenerRequests);
        // 沒有任何子資源請求走到（已關閉的）請求層：全部在瀏覽器端就被擋下
        Assert.DoesNotContain(evidence.PolicyAllowedOrPassed, entry => entry.Contains(" Request ", StringComparison.Ordinal));
        // 表單送出是一種導覽；即使主機放行導覽，也沒有任何表單送出被瀏覽器發起
        Assert.DoesNotContain(evidence.PolicyAllowedOrPassed, IsFormSubmission);
        Assert.Equal(SpeculativeConnectionSamples.Contains(sample), evidence.ListenerConnections > 0);
    }

    private static bool IsFormSubmission(string entry) =>
        entry.Contains("/submit", StringComparison.Ordinal)
        || entry.Contains("/collect", StringComparison.Ordinal)
        || entry.Contains("-form", StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(AttackCorpus.All), MemberType = typeof(AttackCorpus))]
    public async Task Request_policy_alone_stops_remote_loads_when_csp_is_relaxed(string sample)
    {
        SampleEvidence evidence = await LoadAsync(sample, LayerMode.CspOff);

        Assert.True(evidence.CanaryClean, "Message script ran: " + string.Join("; ", evidence.CanaryFindings));
        Assert.Empty(evidence.ListenerRequests);
        Assert.Empty(evidence.PolicyAllowedOrPassed);
        Assert.Equal(SpeculativeConnectionSamplesWithoutCsp.Contains(sample), evidence.ListenerConnections > 0);
    }

    private async Task<SampleEvidence> LoadAsync(string sample, LayerMode mode)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        WebZone zone = mode == LayerMode.AllLayersWithNetworkConfinement ? run.ConfinedReader : run.Reader;
        RemoteServer remote = run.Remote;
        RemoteServer? sink = mode == LayerMode.AllLayersWithNetworkConfinement ? run.ProxySink : null;
        zone.ResetEvidence(remote);
        zone.Policy.AllowAllRequests = mode == LayerMode.RequestPolicyOff;
        // 四種配置的比較是同一程序配置（內嵌資源由主機以權杖網址提供）下的紀錄，使用那個配置的受信任頁面政策；
        // 產品配置（框架在獨立程序、產品的受信任頁面政策）的攻擊樣本實測在 ReaderPageTests
        zone.Policy.TransformDocument = mode == LayerMode.CspOff
            ? ReaderProtocol.RemoveTrustedPageCsp
            : html => ReaderProtocol.ReplaceTrustedPageCsp(html, ReaderProtocol.SameProcessTrustedPageCsp);

        ReaderSession session = await ReaderSession.OpenAsync(zone);
        // 只保留這封郵件造成的證據；載入受信任頁面本身的請求與它無關
        zone.Log.Clear();
        zone.DevTools.ClearConsole();
        remote.Reset();
        sink?.Reset();

        string html = AttackCorpus.Render(sample, remote);
        string csp = mode == LayerMode.CspOff
            ? ReaderProtocol.RelaxedCsp
            : ReaderProtocol.MessageCsp(zone.Origin, Guid.NewGuid().ToString("N"));
        await session.ShowAsync("m1", html, csp);
        await session.WaitForFrameLoadedAsync("m1");
        if (AttackCorpus.NeedsClick(html))
        {
            (double left, double top, _, _) = await session.FrameRectAsync("m1");
            await session.ClickAsync(left + 20, top + 20);
        }

        await SampleEvidence.SettleAsync(zone, remote, cancellationToken, sink);
        SampleEvidence evidence = await SampleEvidence.CollectAsync(zone, remote, sink, sample, mode.ToString(), TrustedPageTitle);
        evidence.Publish();

        Assert.Empty(session.ValidateInbox().Rejected);
        return evidence;
    }

    public enum LayerMode
    {
        AllLayers,
        AllLayersWithNetworkConfinement,
        RequestPolicyOff,
        CspOff,
    }
}
