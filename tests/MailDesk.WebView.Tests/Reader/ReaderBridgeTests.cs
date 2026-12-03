using System.Text.Json;
using System.Text.Json.Nodes;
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
        string csp = ReaderProtocol.FrameCsp;
        object Thread(int revision, JsonObject card, string? sessionId = null) =>
            new { type = "showThread", session = sessionId ?? session.Id, revision, threadId = ReaderSession.ThreadId, hidden = (object?)null, items = new[] { card } };
        JsonObject Card(string id, Action<JsonObject>? edit = null)
        {
            JsonObject card = ReaderCards.Frame(id, "<p>x</p>", csp);
            edit?.Invoke(card);
            return card;
        }

        await zone.PostAsync(Thread(5, Card("accepted")));
        await session.WaitForFrameLoadedAsync("accepted");

        JsonObject strings = JsonNode.Parse(File.ReadAllText(Path.Combine(WebAssets.RepositoryRoot, "src", "web", "src", "reader", "fixtures", "host.init.json")))!["strings"]!.AsObject();
        strings.Remove("pageTitle");
        (object Message, string Reason)[] cases =
        [
            (Thread(5, Card("stale")), "stale-revision"),
            (Thread(6, Card("foreign"), "another-session-0000"), "wrong-session"),
            (new { type = "runScript", session = session.Id, revision = 6, code = "alert(1)" }, "unknown-type"),
            (new { type = "showThread", session = session.Id, revision = 6, threadId = ReaderSession.ThreadId, hidden = (object?)null }, "invalid-payload"),
            (Thread(6, Card("empty-csp", card => card["body"]!["frameCsp"] = " ")), "invalid-payload"),
            (Thread(6, Card("extra", card => card["sandbox"] = "allow-scripts")), "invalid-payload"),
            (Thread(6, Card("bad id!")), "invalid-payload"),
            (Thread(6, Card("unknown-icon", card =>
            {
                JsonObject attachment = ReaderCards.Attachment("1", "a.exe");
                attachment["icon"] = "script";
                card["attachments"] = new JsonArray(attachment);
            })), "invalid-payload"),
            (new { type = "updateCard", session = session.Id, revision = 6, messageId = "not-shown", expanded = true }, "invalid-payload"),
            (new { type = "init", session = session.Id, revision = 6, strings, language = "zh-Hant-TW", reducedMotion = false }, "invalid-payload"),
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
            Assert.Equal("host", last.GetProperty("source").GetString());
        }

        JsonElement frames = await zone.EvaluateAsync("[...document.querySelectorAll('iframe')].map(f => f.dataset.messageId)");
        Assert.Equal(["accepted"], frames.EnumerateArray().Select(frame => frame.GetString()));
        Assert.Equal(ReadingSandboxTests.TrustedPageTitle, await zone.DocumentTitleAsync());
        Assert.Empty(session.ValidateInbox().Rejected);
    }

    [Fact]
    public async Task Host_rejects_page_messages_that_break_the_protocol()
    {
        WebZone zone = run.Reader;
        zone.ResetEvidence(run.Remote);
        ReaderSession session = await ReaderSession.OpenAsync(zone);
        await session.ShowAsync("m1", "<p>ok</p>", ReaderProtocol.FrameCsp);
        await session.WaitForFrameLoadedAsync("m1");

        // 模擬受信任頁面被破壞後送出的訊息：主機必須逐一拒絕，不能因為來自受信任頁面就照單全收
        string id = session.Id;
        await zone.ExecuteScriptAsync($$"""
            chrome.webview.postMessage({ type: 'openFile', session: '{{id}}', revision: 1, path: 'C:\\Windows\\win.ini' });
            chrome.webview.postMessage({ type: 'toggleCard', session: 'another-session-0000', revision: 2, messageId: 'm1', expanded: false });
            chrome.webview.postMessage({ type: 'toggleCard', session: '{{id}}', revision: 2, messageId: 'm1', expanded: false });
            chrome.webview.postMessage({ type: 'toggleCard', session: '{{id}}', revision: 1, messageId: 'm1', expanded: false });
            chrome.webview.postMessage({ type: 'toggleCard', session: '{{id}}', revision: 2, messageId: 'm 1', expanded: false });
            chrome.webview.postMessage({ type: 'attachmentAction', session: '{{id}}', revision: 2, messageId: 'm1', attachmentId: '1', action: 'save', path: 'C:\\' });
            chrome.webview.postMessage('ready');
            """);
        await zone.Inbox.WaitForAsync(m => m.ValueKind == JsonValueKind.String, "the injected messages to arrive");

        IReadOnlyList<string> reasons = [.. session.ValidateInbox().Rejected.Select(rejection => rejection.Reason)];
        Assert.Equal(["unknown-type", "wrong-session", "stale-revision", "invalid-payload", "invalid-payload", "malformed"], reasons);
    }

    [Theory]
    [InlineData("""{"type":"ready","session":"0123456789abcdef","revision":2}""", null)]
    [InlineData("""{"type":"toggleCard","session":"0123456789abcdef","revision":3,"messageId":"m1","expanded":true}""", null)]
    [InlineData("""{"type":"rejected","session":"0123456789abcdef","revision":3,"reason":"malformed","rejectedType":null,"source":"frame"}""", null)]
    [InlineData("""{"type":"toggleCard","session":"0123456789abcdef","revision":1,"messageId":"m1","expanded":true}""", "stale-revision")]
    [InlineData("""{"type":"toggleCard","session":"0123456789abcdef","revision":3,"messageId":"m 1","expanded":true}""", "invalid-payload")]
    [InlineData("""{"type":"toggleCard","session":"0123456789abcdef","revision":3,"messageId":"m1","expanded":"yes"}""", "invalid-payload")]
    [InlineData("""{"type":"attachmentAction","session":"0123456789abcdef","revision":3,"messageId":"m1","attachmentId":"1.2","action":"run"}""", "invalid-payload")]
    [InlineData("""{"type":"rejected","session":"0123456789abcdef","revision":3,"reason":"malformed","rejectedType":null,"source":"elsewhere"}""", "invalid-payload")]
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

    /// <summary>閱讀頁的協定範例檔中，頁面送出的每一則訊息都符合主機端的規則（兩端共用同一份範例）。</summary>
    [Fact]
    public void Host_side_validator_accepts_every_page_message_example()
    {
        string directory = Path.Combine(WebAssets.RepositoryRoot, "src", "web", "src", "reader", "fixtures");
        string[] examples = Directory.GetFiles(directory, "page.*.json");
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in examples)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            Assert.True(ReaderProtocol.Validate(document.RootElement, "0123456789abcdef", lastRevision: 0) is null, $"{Path.GetFileName(file)} was rejected.");
            types.Add(document.RootElement.GetProperty("type").GetString() ?? string.Empty);
        }

        Assert.Equal(ReaderProtocol.PageMessageTypes.Order(StringComparer.Ordinal), types.Order(StringComparer.Ordinal));
    }
}
