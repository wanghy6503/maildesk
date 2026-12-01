using Microsoft.Web.WebView2.Core;

namespace MailDesk.DesignSystem.Web;

/// <summary>
/// 網頁區的瀏覽器環境。值相同的選項共用同一個環境，也就是同一組瀏覽器程序；
/// 瀏覽器引擎本身限制同一個使用者資料資料夾只能以同一組參數使用。
/// </summary>
/// <param name="UserDataFolder">瀏覽器的使用者資料資料夾。</param>
public sealed record WebRegionEnvironmentOptions(string UserDataFolder)
{
    /// <summary>
    /// 讓網頁內容不依顯示器的色彩描述檔轉換顏色。WPF 不做色彩轉換，
    /// 所以只有這樣網頁區的表面色才會與相鄰的 WPF 表面是相同的像素值。
    /// </summary>
    public const string DefaultBrowserArguments = "--force-color-profile=srgb";

    /// <summary>額外的瀏覽器參數，多個參數以空白分隔。同一個參數出現多次時只有最後一個生效。</summary>
    public string AdditionalBrowserArguments { get; init; } = DefaultBrowserArguments;
}

/// <summary>依選項共用的瀏覽器環境。只能在介面執行緒上使用。</summary>
internal static class WebRegionEnvironments
{
    private static readonly Dictionary<WebRegionEnvironmentOptions, Task<CoreWebView2Environment>> Shared = [];

    public static Task<CoreWebView2Environment> GetAsync(WebRegionEnvironmentOptions options)
    {
        if (!Shared.TryGetValue(options, out Task<CoreWebView2Environment>? environment))
        {
            environment = CreateAsync(options);
            Shared[options] = environment;
        }

        return environment;
    }

    private static async Task<CoreWebView2Environment> CreateAsync(WebRegionEnvironmentOptions options)
    {
        try
        {
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                options.UserDataFolder,
                new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = options.AdditionalBrowserArguments });

            // 最後一個網頁區關閉後瀏覽器程序會結束；之後的網頁區重新建立環境，而不是沿用已經結束的那一個
            environment.BrowserProcessExited += (_, _) => Shared.Remove(options);
            return environment;
        }
        catch
        {
            Shared.Remove(options);
            throw;
        }
    }
}
