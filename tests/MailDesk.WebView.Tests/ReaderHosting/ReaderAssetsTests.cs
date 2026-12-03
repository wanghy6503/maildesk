using System.Text;
using MailDesk.Desktop.Reading;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>資產的請求處理，不需要瀏覽器：包含瀏覽器自己會先正規化掉、但主機不能依賴瀏覽器處理的路徑。</summary>
public sealed class ReaderAssetsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MailDesk.WebView.Tests", $"reader-assets-{Environment.ProcessId}-{Guid.NewGuid():N}");
    private readonly ReaderAssets _assets;

    public ReaderAssetsTests() => _assets = new ReaderAssets(TestTrustedPage.Write(_root));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("https://reader.maildesk.invalid/index.html?session=0123456789abcdef", "text/html; charset=utf-8")]
    [InlineData("https://reader.maildesk.invalid/", "text/html; charset=utf-8")]
    [InlineData("https://reader.maildesk.invalid/page.js", "text/javascript; charset=utf-8")]
    [InlineData("https://reader.maildesk.invalid/page.css", "text/css; charset=utf-8")]
    [InlineData("https://reader.maildesk.invalid/nested/data.json", "application/json; charset=utf-8")]
    [InlineData("https://READER.MAILDESK.INVALID/page.js", "text/javascript; charset=utf-8")]
    public void Assets_are_served_with_their_type_and_the_protective_headers(string uri, string contentType)
    {
        ReaderAssetResponse response = _assets.Respond("GET", uri, origin: null);

        Assert.Equal(200, response.StatusCode);
        Assert.Null(response.Refusal);
        Dictionary<string, string> headers = Headers(response);
        Assert.Equal(contentType, headers["Content-Type"]);
        Assert.Equal("nosniff", headers["X-Content-Type-Options"]);
        Assert.Equal("no-store", headers["Cache-Control"]);
        Assert.Equal("no-referrer", headers["Referrer-Policy"]);
        Assert.Equal(contentType.StartsWith("text/html", StringComparison.Ordinal), headers.ContainsKey("Content-Security-Policy"));
    }

    [Fact]
    public void The_page_document_carries_the_trusted_page_content_security_policy()
    {
        ReaderAssetResponse response = _assets.Respond("GET", "https://reader.maildesk.invalid/index.html", origin: ReaderBrowser.Origin);

        Assert.Equal(
            "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-src http: https:; form-action 'none'; base-uri 'none'",
            Headers(response)["Content-Security-Policy"]);
        Assert.Equal(TestTrustedPage.Index, Encoding.UTF8.GetString(response.Content));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    [InlineData("get")]
    public void Only_get_is_answered(string method) =>
        AssertRefused(_assets.Respond(method, "https://reader.maildesk.invalid/page.js", null), ReaderAssetRefusal.Method);

    [Theory]
    [InlineData("http://reader.maildesk.invalid/page.js")]
    [InlineData("https://reader.maildesk.invalid:8443/page.js")]
    [InlineData("https://other.maildesk.invalid/page.js")]
    [InlineData("https://reader.maildesk.invalid.example.com/page.js")]
    [InlineData("https://user:pw@reader.maildesk.invalid/page.js")]
    [InlineData("https://remote.example.com/page.js")]
    [InlineData("data:text/html,hi")]
    [InlineData("not a url")]
    public void Requests_for_any_other_origin_are_refused(string uri) =>
        AssertRefused(_assets.Respond("GET", uri, null), ReaderAssetRefusal.Origin);

    [Theory]
    [InlineData("null")]
    [InlineData("https://remote.example.com")]
    [InlineData("https://reader.maildesk.invalid:8443")]
    public void Requests_carrying_another_origin_are_refused(string origin) =>
        AssertRefused(_assets.Respond("GET", "https://reader.maildesk.invalid/page.js", origin), ReaderAssetRefusal.Origin);

    [Theory]
    [InlineData("https://reader.maildesk.invalid/../outside-secret.txt")]
    [InlineData("https://reader.maildesk.invalid/%2e%2e/outside-secret.txt")]
    [InlineData("https://reader.maildesk.invalid/..%5Coutside-secret.txt")]
    [InlineData("https://reader.maildesk.invalid/nested%5C..%5C..%5Coutside-secret.txt")]
    [InlineData("https://reader.maildesk.invalid/%2E%2E%2Foutside-secret.txt")]
    [InlineData("https://reader.maildesk.invalid/..%2F..%2Foutside-secret.txt")]
    [InlineData("https://reader.maildesk.invalid/C:%5CWindows%5Cwin.ini")]
    [InlineData("https://reader.maildesk.invalid/index.html%3A%3A%24DATA")]
    [InlineData("https://reader.maildesk.invalid/index.html%00.js")]
    [InlineData("https://reader.maildesk.invalid/missing.js")]
    [InlineData("https://reader.maildesk.invalid/nested")]
    public void Paths_outside_the_asset_folder_or_naming_no_file_are_refused(string uri)
    {
        ReaderAssetResponse response = _assets.Respond("GET", uri, null);

        AssertRefused(response, ReaderAssetRefusal.Path);
        Assert.DoesNotContain("secret", Encoding.UTF8.GetString(response.Content), StringComparison.Ordinal);
    }

    [Fact]
    public void Files_that_are_not_web_assets_are_refused() =>
        AssertRefused(_assets.Respond("GET", "https://reader.maildesk.invalid/notes.txt", null), ReaderAssetRefusal.Type);

    [Fact]
    public void Refusals_carry_the_same_protective_headers()
    {
        Dictionary<string, string> headers = Headers(_assets.Respond("POST", "https://reader.maildesk.invalid/page.js", null));

        Assert.Equal(("nosniff", "no-store", "no-referrer"), (headers["X-Content-Type-Options"], headers["Cache-Control"], headers["Referrer-Policy"]));
        Assert.False(headers.ContainsKey("Content-Type"));
    }

    private static void AssertRefused(ReaderAssetResponse response, ReaderAssetRefusal refusal)
    {
        Assert.Equal(403, response.StatusCode);
        Assert.Equal(refusal, response.Refusal);
        Assert.Empty(response.Content);
    }

    private static Dictionary<string, string> Headers(ReaderAssetResponse response) =>
        response.Headers.Split("\r\n").Select(line => line.Split(": ", 2)).ToDictionary(parts => parts[0], parts => parts[1], StringComparer.OrdinalIgnoreCase);
}
