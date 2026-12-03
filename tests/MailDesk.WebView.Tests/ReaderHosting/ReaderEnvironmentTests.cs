using System.Globalization;
using MailDesk.DesignSystem.Web;
using MailDesk.Desktop.Reading;
using MailDesk.WebView.Tests.Harness;
using Microsoft.Web.WebView2.Core;
using WebRegionControl = MailDesk.DesignSystem.Web.WebRegion;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>閱讀區的瀏覽器環境：自己的使用者資料夾、不與其他網頁區共用 Cookie、瀏覽器的語言是介面語言。</summary>
public sealed class ReaderEnvironmentTests
{
    private const string Evidence = "reader-host.jsonl";

    [Fact]
    public void The_environment_uses_its_own_folder_the_interface_language_and_the_black_hole_for_every_connection()
    {
        WebRegionEnvironmentOptions options = ReaderBrowser.EnvironmentOptions(@"C:\profile\webview\reader", 50123, CultureInfo.GetCultureInfo("en"));

        Assert.Equal(@"C:\profile\webview\reader", options.UserDataFolder);
        Assert.Equal(
            "--force-color-profile=srgb --lang=en --proxy-server=\"http://127.0.0.1:50123\" --proxy-bypass-list=\"<-loopback>\"",
            options.AdditionalBrowserArguments);
        Assert.DoesNotContain("IsolateSandboxedIframes", options.AdditionalBrowserArguments, StringComparison.Ordinal);
    }

    [Fact]
    public Task The_reader_has_its_own_user_data_folder_and_shares_no_cookies_with_other_web_regions() => ReaderWindow.RunAsync(async w =>
    {
        string profile = Path.Combine(w.Root, "profile");
        WebRegionControl shell = w.AddRegion(new WebRegionEnvironmentOptions(Path.Combine(profile, "webview")), "<p>shell</p>");
        WebRegionControl editor = w.AddRegion(new WebRegionEnvironmentOptions(Path.Combine(profile, "webview", "editor")), "<p>editor</p>");
        await ReaderWindow.WaitUntilAsync(() => shell.CoreWebView2 is not null && editor.CoreWebView2 is not null, "the other browsers are created", 20000);

        (string Name, CoreWebView2 Core)[] browsers = [("reader", w.Core), ("shell", shell.CoreWebView2!), ("editor", editor.CoreWebView2!)];
        foreach ((string name, CoreWebView2 core) in browsers)
        {
            core.CookieManager.AddOrUpdateCookie(core.CookieManager.CreateCookie("probe", name, ReaderBrowser.HostName, "/"));
        }

        List<object> seen = [];
        foreach ((string name, CoreWebView2 core) in browsers)
        {
            List<CoreWebView2Cookie> cookies = await core.CookieManager.GetCookiesAsync($"{ReaderBrowser.Origin}/");
            string[] values = [.. cookies.Where(cookie => cookie.Name == "probe").Select(cookie => cookie.Value)];
            seen.Add(new { name, folder = core.Environment.UserDataFolder, browserProcess = core.BrowserProcessId, values });
            Assert.Equal([name], values);
        }

        EvidenceFile.Append(Evidence, new { check = "separate user data folders", seen });
        Assert.Equal(Path.Combine(profile, "webview", "reader"), w.Core.Environment.UserDataFolder);
        Assert.Equal(3, browsers.Select(browser => browser.Core.Environment.UserDataFolder).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(3, browsers.Select(browser => browser.Core.BrowserProcessId).Distinct().Count());
    });

    [Theory]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("en", "en")]
    public Task The_browser_language_is_the_interface_language(string culture, string expectedPrefix) => ReaderWindow.RunAsync(
        async w =>
        {
            string language = (await w.EvaluateAsync("navigator.language")).Trim('"');

            EvidenceFile.Append(Evidence, new { check = "browser language", culture, language });
            Assert.StartsWith(expectedPrefix, language, StringComparison.Ordinal);
        },
        language: CultureInfo.GetCultureInfo(culture));
}
