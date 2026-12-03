using System.Globalization;
using MailDesk.DesignSystem.Web;

namespace MailDesk.Desktop.Reading;

/// <summary>閱讀區瀏覽器的固定值：受信任頁面的來源、它的內容安全政策與瀏覽器的啟動參數。</summary>
public static class ReaderBrowser
{
    /// <summary>
    /// 受信任頁面的主機名稱。<c>.invalid</c> 是保留、不可能解析的網域，這個名稱的請求只會由主機回應。
    /// </summary>
    public const string HostName = "reader.maildesk.invalid";

    /// <summary>受信任頁面的來源；主機只接受這個來源的訊息與資產請求。</summary>
    public const string Origin = "https://" + HostName;

    /// <summary>受信任頁面的文件。</summary>
    public const string PagePath = "/index.html";

    /// <summary>
    /// 受信任頁面的內容安全政策，以回應標頭隨頁面送出，與頁面自己宣告的相同。郵件框架（<c>srcdoc</c>）繼承它，所以它也是郵件能載入內容的上限。
    /// <c>frame-src</c> 不能是 <c>'none'</c>：使用者按下郵件中的連結時，政策會先於主機的取消擋下導覽，把郵件框架換成錯誤頁；
    /// 允許 <c>http:</c> 與 <c>https:</c> 之後由主機取消，郵件留在原處。受信任頁面只建立 <c>srcdoc</c> 框架、瀏覽器也沒有對外網路，
    /// 所以這不會讓任何框架載入遠端內容。
    /// </summary>
    public const string TrustedPageContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-src http: https:; form-action 'none'; base-uri 'none'";

    /// <summary>
    /// 閱讀區的瀏覽器環境：自己的使用者資料資料夾；色彩不依顯示器轉換；瀏覽器的語言是介面語言；
    /// 所有對外連線（包含迴路位址，瀏覽器預設讓它繞過代理伺服器）都送到本機黑洞，瀏覽器因此沒有任何對外網路。
    /// </summary>
    /// <param name="userDataFolder">閱讀區專用的使用者資料資料夾，不與其他網頁區共用。</param>
    /// <param name="blackHolePort">本機黑洞監聽的埠。</param>
    /// <param name="language">介面語言。</param>
    public static WebRegionEnvironmentOptions EnvironmentOptions(string userDataFolder, int blackHolePort, CultureInfo language)
    {
        ArgumentException.ThrowIfNullOrEmpty(userDataFolder);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blackHolePort);
        ArgumentNullException.ThrowIfNull(language);
        List<string> arguments = [WebRegionEnvironmentOptions.DefaultBrowserArguments];
        if (language.Name.Length > 0)
        {
            arguments.Add($"--lang={language.Name}");
        }

        arguments.Add(string.Create(CultureInfo.InvariantCulture, $"--proxy-server=\"http://127.0.0.1:{blackHolePort}\""));
        arguments.Add("--proxy-bypass-list=\"<-loopback>\"");
        return new WebRegionEnvironmentOptions(userDataFolder) { AdditionalBrowserArguments = string.Join(' ', arguments) };
    }
}
