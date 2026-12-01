using System.Text.Json;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>閱讀頁橋接協定：雙方都拒絕未知型別、錯誤的工作階段、過期的修訂與格式不符的訊息。</summary>
public sealed class ReaderBridgeTests(WebViewTestRun run)
{
    [Fact]
    public async Task Page_rejects_and_reports_stale_foreign_unknown_and_malformed_host_messages()
    {
        WebZone zone = run.Reader;
        zone.ResetEvidence(run.Remote);
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        string csp = ReaderProtocol.MessageCsp(zone.Origin, Guid.NewGuid().ToString("N"));

        await zone.PostAsync(new { type = "showMessage", session = session.Id, revision = 5, id = "accepted", html = "<p>ok</p>", csp });
        await session.WaitForFrameLoadedAsync("accepted");

        (object Message, string Reason)[] cases =
        [
            (new { type = "showMessage", session = session.Id, revision = 5, id = "stale", html = "<p>x</p>", csp }, "stale-revision"),
            (new { type = "showMessage", session = "another-session-0000", revision = 6, id = "foreign", html = "<p>x</p>", csp }, "wrong-session"),
            (new { type = "runScript", session = session.Id, revision = 6, code = "alert(1)" }, "unknown-type"),
            (new { type = "showMessage", session = session.Id, revision = 6, id = "no-csp", html = "<p>x</p>" }, "invalid-payload"),
            (new { type = "showMessage", session = session.Id, revision = 6, id = "empty-csp", html = "<p>x</p>", csp = " " }, "invalid-payload"),
            (new { type = "showMessage", session = session.Id, revision = 6, id = "extra", html = "<p>x</p>", csp, sandbox = "allow-scripts" }, "invalid-payload"),
            (new { type = "showMessage", session = session.Id, revision = 6, id = "bad id!", html = "<p>x</p>", csp }, "invalid-payload"),
            (new { type = "clear", session = session.Id, revision = -1 }, "malformed"),
            ("just a string", "malformed"),
        ];

        int answered = 0;
        foreach ((object message, string reason) in cases)
        {
            await zone.PostAsync(message);
            answered++;
            int expectedCount = answered;
            await zone.Inbox.WaitForAsync(
                _ => zone.Inbox.Messages.Count(m => BridgeInbox.IsType(m, "rejected")) >= expectedCount,
                $"the page to reject a message with reason {reason}");
            JsonElement last = zone.Inbox.Messages.Last(m => BridgeInbox.IsType(m, "rejected"));
            Assert.Equal(reason, last.GetProperty("reason").GetString());
        }

        JsonElement frames = await zone.EvaluateAsync("[...document.querySelectorAll('iframe')].map(f => f.dataset.messageId)");
        Assert.Equal(["accepted"], frames.EnumerateArray().Select(frame => frame.GetString()));
    }

    [Fact]
    public async Task Host_rejects_page_messages_that_break_the_protocol()
    {
        WebZone zone = run.Reader;
        zone.ResetEvidence(run.Remote);
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        await session.ShowAsync("m1", "<p>ok</p>", ReaderProtocol.MessageCsp(zone.Origin, Guid.NewGuid().ToString("N")));
        await session.WaitForFrameLoadedAsync("m1");

        // 模擬受信任頁面被破壞後送出的訊息：主機必須逐一拒絕，不能因為來自受信任頁面就照單全收
        string id = session.Id;
        await zone.ExecuteScriptAsync($$"""
            chrome.webview.postMessage({ type: 'openFile', session: '{{id}}', revision: 1, path: 'C:\\Windows\\win.ini' });
            chrome.webview.postMessage({ type: 'frameLoaded', session: 'another-session-0000', revision: 1, id: 'm1', height: 10 });
            chrome.webview.postMessage({ type: 'frameLoaded', session: '{{id}}', revision: 0, id: 'm1', height: 10 });
            chrome.webview.postMessage({ type: 'frameLoaded', session: '{{id}}', revision: 1, id: 'm1', height: -5 });
            chrome.webview.postMessage({ type: 'frameLoaded', session: '{{id}}', revision: 1, id: 'm1', height: 10, html: '<script>' });
            chrome.webview.postMessage('ready');
            """);
        await zone.Inbox.WaitForAsync(m => m.ValueKind == JsonValueKind.String, "the injected messages to arrive");

        IReadOnlyList<string> reasons = [.. session.ValidateInbox().Rejected.Select(rejection => rejection.Reason)];
        Assert.Equal(["unknown-type", "wrong-session", "stale-revision", "invalid-payload", "invalid-payload", "malformed"], reasons);
    }

    [Theory]
    [InlineData("""{"type":"ready","session":"0123456789abcdef","revision":2}""", null)]
    [InlineData("""{"type":"frameLoaded","session":"0123456789abcdef","revision":3,"id":"m1","height":120}""", null)]
    [InlineData("""{"type":"frameLoaded","session":"0123456789abcdef","revision":1,"id":"m1","height":120}""", "stale-revision")]
    [InlineData("""{"type":"frameLoaded","session":"0123456789abcdef","revision":3,"id":"m 1","height":120}""", "invalid-payload")]
    [InlineData("""{"type":"frameLoaded","session":"0123456789abcdef","revision":3,"id":"m1","height":1.5}""", "invalid-payload")]
    [InlineData("""{"type":"ready","session":"fedcba9876543210","revision":3}""", "wrong-session")]
    [InlineData("""{"type":"ready","session":"short","revision":3}""", "malformed")]
    [InlineData("""{"type":"ready","session":"0123456789abcdef","revision":"3"}""", "malformed")]
    [InlineData("""{"type":"navigate","session":"0123456789abcdef","revision":3}""", "unknown-type")]
    [InlineData("""[1,2,3]""", "malformed")]
    public void Host_side_validator_applies_the_page_message_rules(string json, string? expected)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, ReaderProtocol.Validate(document.RootElement, "0123456789abcdef", lastRevision: 2));
    }
}
