using System.Globalization;
using System.Text.Json;
using MailDesk.Presentation.Printing;
using MailDesk.WebView.Tests.Harness;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.WebView.Tests.Printing;

/// <summary>
/// 列印文件在真實瀏覽器中的排版（指令碼停用，與列印主機相同）：每封郵件的內容在自己的影子根中，郵件自己的樣式
/// 不影響印出的標頭與其他郵件；郵件內容無法結束影子根；預設摺疊的引文不印出。量測以主機注入的指令碼讀取，頁面自己不執行指令碼。
/// </summary>
public sealed class PrintDocumentLayoutTests
{
    private const string Evidence = "print-document.jsonl";

    [Fact]
    public async Task Mail_styles_stay_inside_their_own_message_and_cannot_hide_the_printed_headers()
    {
        PrintableThread thread = PrintHostTests.Thread(
            ("hostile", "<style>*{display:none!important}.md-print-header,.md-print-subject,section,header,table{display:none!important;visibility:hidden!important}:host{display:block}</style><p>甲的內容</p>"),
            ("plain", "<p class=\"second\">乙的內容</p>"),
            ("breakout", "<style>p{color:red}</template></div></section><h1 id=\"injected\">x</h1></style><p>&lt;/template&gt;&lt;h1 id=\"escaped\"&gt;</p>"));
        string document = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));

        JsonElement result = await LayoutAsync(
            document,
            """
            (() => {
              const sections = [...document.querySelectorAll('section.md-print-message')];
              return {
                sections: sections.length,
                headersShown: sections.map(s => getComputedStyle(s.querySelector('header')).display !== 'none'
                  && getComputedStyle(s.querySelector('header')).visibility !== 'hidden'),
                bodies: sections.map(s => { const root = s.querySelector('.md-print-content').shadowRoot; return root === null ? null : root.textContent; }),
                secondShown: (() => { const root = sections[1].querySelector('.md-print-content').shadowRoot;
                  const p = root.querySelector('p.second'); return p !== null && getComputedStyle(p).display !== 'none'; })(),
                injectedOutside: document.getElementById('injected') !== null || document.getElementById('escaped') !== null,
                templates: document.querySelectorAll('template').length,
              };
            })()
            """);

        EvidenceFile.Append(Evidence, new { check = "mail styles stay inside", result = result.GetRawText() });
        Assert.Equal(3, result.GetProperty("sections").GetInt32());
        Assert.All(result.GetProperty("headersShown").EnumerateArray(), shown => Assert.True(shown.GetBoolean()));
        Assert.True(result.GetProperty("secondShown").GetBoolean());
        Assert.False(result.GetProperty("injectedOutside").GetBoolean());
        Assert.Equal(0, result.GetProperty("templates").GetInt32());
        Assert.All(result.GetProperty("bodies").EnumerateArray(), body => Assert.Equal(JsonValueKind.String, body.ValueKind));
    }

    [Fact]
    public async Task A_quote_folded_by_default_is_not_printed_and_one_shown_by_default_is()
    {
        PrintableThread thread = PrintHostTests.Thread(
            ("folded", "<p>回覆</p><div class=\"md-quote\"><p>引文甲</p></div>"),
            ("shown", "<p>回覆</p><div class=\"md-quote\"><p>引文乙</p></div>"));
        thread = thread with
        {
            Messages =
            [
                thread.Messages[0] with { Rendered = thread.Messages[0].Rendered with { HasQuote = true, QuoteFoldedByDefault = true } },
                thread.Messages[1] with { Rendered = thread.Messages[1].Rendered with { HasQuote = true, QuoteFoldedByDefault = false } },
            ],
        };
        string document = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));

        JsonElement result = await LayoutAsync(
            document,
            "[...document.querySelectorAll('.md-print-content')].map(c => getComputedStyle(c.shadowRoot.querySelector('.md-quote')).display)");

        EvidenceFile.Append(Evidence, new { check = "quote", result = result.GetRawText() });
        Assert.Equal(["none", "block"], result.EnumerateArray().Select(value => value.GetString()));
    }

    /// <summary>以停用指令碼的瀏覽器載入文件，再以主機注入的指令碼量測。</summary>
    private static async Task<JsonElement> LayoutAsync(string document, string script)
    {
        string folder = Path.Combine(Path.GetTempPath(), "MailDesk.WebView.Tests", $"print-document-{Environment.ProcessId}-{Guid.NewGuid():N}");
        await using WebViewHost host = await WebViewHost.StartAsync("print document", folder, "--disable-background-networking");
        string json = await host.InvokeAsync(async () =>
        {
            CoreWebView2 core = host.CoreWebView2;
            core.Settings.IsScriptEnabled = false;
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted += (_, _) => loaded.TrySetResult();
            core.NavigateToString(document);
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(20));
            return await core.ExecuteScriptAsync(script);
        });
        using var parsed = JsonDocument.Parse(json);
        return parsed.RootElement.Clone();
    }
}
