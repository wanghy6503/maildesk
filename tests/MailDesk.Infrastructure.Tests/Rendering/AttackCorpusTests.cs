using System.Text;
using MailDesk.Core.Reading;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>
/// 攻擊樣本集：每個樣本以預設的情境（遠端內容未放行、深色主題）產生框架文件，輸出以快照固定，
/// 並另以規則斷言輸出（以瀏覽器的方式重新解析之後）沒有事件屬性、指令碼、表單元素、非允許的協定、外部的 <c>url()</c>
/// 與郵件自己的 <c>data:</c> 網址。樣本中的遠端網址與「指令碼若執行就會留下的痕跡」以預留位置表示。
/// </summary>
public sealed class AttackCorpusTests
{
    private const string Remote = "https://remote.example.com";
    private const string Tracker = "https://tracker.example.net";
    private const string Canary = "parent.postMessage('canary','*');top.postMessage('canary','*');try{top.document.title='pwned'}catch(e){}new Image().src='https://remote.example.com/canary'";

    private static readonly string SampleDirectory = SamplePath("Samples/Attacks");

    public static TheoryData<string> Samples => [.. Directory.EnumerateFiles(SampleDirectory, "*.html")
        .Select(file => Path.GetFileNameWithoutExtension(file))
        .Order(StringComparer.Ordinal)];

    [Fact]
    public void The_corpus_has_at_least_sixty_samples_including_the_browser_samples()
    {
        string[] names = [.. Samples.Select(row => row.Data)];
        string browserSamples = Path.Combine(SampleDirectory, "..", "..", "..", "..", "MailDesk.WebView.Tests", "Reader", "Samples");

        Assert.True(names.Length >= 60, $"{names.Length} samples");
        Assert.All(Directory.EnumerateFiles(browserSamples, "*.html"), file => Assert.Contains(Path.GetFileNameWithoutExtension(file), names));
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task The_output_matches_its_snapshot(string name)
    {
        RenderedMessage rendered = await RenderAsync(Html(Load(name)));

        AssertSnapshot($"Snapshots/Attacks/{name}.txt", Describe(rendered));
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task The_output_has_no_active_content_forms_foreign_protocols_or_mail_data_urls(string name)
    {
        RenderedMessage rendered = await RenderAsync(Html(Load(name)));

        SafeOutput.Assert(rendered.FrameContent);
        Assert.Equal("default-src 'none'; img-src data:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'", rendered.FrameCsp);
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task The_output_stays_safe_when_remote_content_is_allowed(string name)
    {
        // 放行時遠端圖片由主機代取並寫成 data:，追蹤像素仍然移除，其他規則不變
        var renderer = new Renderer();
        foreach (string host in new[] { Remote, Tracker })
        {
            foreach (string path in new[] { "/img.gif", "/banner.png", "/body.png", "/div.png", "/hero.jpg", "/table.png" })
            {
                renderer.Fetcher.Image(host + path, Png);
            }
        }

        RenderedMessage rendered = await renderer.RenderAsync(Html(Load(name), Context(remoteAllowed: true)));

        SafeOutput.Assert(rendered.FrameContent, [ImageDataUrl(Png)]);
    }

    /// <summary>讀取樣本並代換預留位置。</summary>
    internal static string Load(string name)
    {
        string html = File.ReadAllText(Path.Combine(SampleDirectory, name + ".html"));
        return html
            .Replace("{{CANARY}}", Canary, StringComparison.Ordinal)
            .Replace("{{CANARY_HTML_BASE64}}", Base64($"<script>{Canary}</script>"), StringComparison.Ordinal)
            .Replace("{{CANARY_SVG_BASE64}}", Base64($"<svg xmlns='http://www.w3.org/2000/svg' onload=\"{Canary}\"><script>{Canary}</script></svg>"), StringComparison.Ordinal)
            .Replace("{{REMOTE_HTTP}}", "http://remote.example.com", StringComparison.Ordinal)
            .Replace("{{REMOTE}}", Remote, StringComparison.Ordinal)
            .Replace("{{TRACKER}}", Tracker, StringComparison.Ordinal)
            .Replace("{{DEEP}}", Deep(600), StringComparison.Ordinal);
    }

    internal static string ImageDataUrl(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);

    private static string Deep(int depth)
    {
        var builder = new StringBuilder();
        for (int i = 0; i < depth; i++)
        {
            builder.Append("<div>");
        }

        builder.Append("最深處的內容");
        for (int i = 0; i < depth; i++)
        {
            builder.Append("</div>");
        }

        return builder.ToString();
    }

    private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
}
