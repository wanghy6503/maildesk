using System.Globalization;
using MailDesk.DesignSystem.Web;
using MailDesk.Presentation.Compose.Editor;

namespace MailDesk.Desktop.Compose;

/// <summary>
/// 編輯器瀏覽器的固定值：編輯器頁面與內嵌圖片的來源、頁面的內容安全政策與瀏覽器的啟動參數。
/// 編輯器與閱讀區是兩個信任區，使用不同的虛擬主機名稱與使用者資料資料夾，不共用 Cookie、儲存與橋接。
/// </summary>
public static class ComposeBrowser
{
    /// <summary>編輯器頁面資產的主機名稱。<c>.invalid</c> 是保留、不可能解析的網域，這個名稱的請求只會由主機回應。</summary>
    public const string HostName = "compose.maildesk.invalid";

    /// <summary>編輯器頁面的來源；主機只接受這個來源的訊息與資產請求。</summary>
    public const string Origin = "https://" + HostName;

    /// <summary>編輯器頁面的文件。</summary>
    public const string PagePath = "/index.html";

    /// <summary>內嵌圖片的主機名稱；網址是 <c>https://compose-images.maildesk.invalid/&lt;工作階段&gt;/&lt;代號&gt;</c>。</summary>
    public const string ImageHostName = "compose-images.maildesk.invalid";

    /// <summary>
    /// 編輯器頁面的內容安全政策，以回應標頭隨頁面送出，與頁面自己宣告的相同：只執行自己的指令碼與樣式（不允許行內樣式），
    /// 圖片只能是自己的資產、內嵌圖片的虛擬主機與 <c>data:</c>，不能連線、不能送出表單。引文的 <c>srcdoc</c> 框架繼承它。
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' " + ComposeEditorProtocol.ImageOrigin
        + " data:; frame-src 'self'; connect-src 'none'; form-action 'none'; base-uri 'none'";

    /// <summary>
    /// 編輯器的瀏覽器環境：自己的使用者資料資料夾；色彩不依顯示器轉換；瀏覽器的語言是編輯器的語言（拼字檢查依它）；
    /// 所有對外連線（包含迴路位址）都送到本機黑洞，瀏覽器因此沒有任何對外網路。
    /// </summary>
    /// <param name="userDataFolder">編輯器專用的使用者資料資料夾，不與閱讀區或其他網頁區共用。</param>
    /// <param name="blackHolePort">本機黑洞監聽的埠。</param>
    /// <param name="language">編輯器的語言標記，例如 <c>zh-TW</c>。</param>
    public static WebRegionEnvironmentOptions EnvironmentOptions(string userDataFolder, int blackHolePort, string language)
    {
        ArgumentException.ThrowIfNullOrEmpty(userDataFolder);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blackHolePort);
        ArgumentException.ThrowIfNullOrEmpty(language);
        string arguments = string.Join(
            ' ',
            WebRegionEnvironmentOptions.DefaultBrowserArguments,
            $"--lang={language}",
            string.Create(CultureInfo.InvariantCulture, $"--proxy-server=\"http://127.0.0.1:{blackHolePort}\""),
            "--proxy-bypass-list=\"<-loopback>\"");
        return new WebRegionEnvironmentOptions(userDataFolder) { AdditionalBrowserArguments = arguments };
    }
}
