using System.Text.Json;
using System.Text.Json.Nodes;

namespace MailDesk.E2E.Tests.Harness;

/// <summary>
/// 啟動前寫進設定檔目錄的設定，以及執行結束後讀回來的內容。
/// 測試不引用應用程式的組件，因此區段的內容以匿名物件表示；屬性名稱與保存的格式一樣是首字小寫。
/// </summary>
internal sealed class ProfileSettings
{
    public const string WindowSection = "window";
    public const string LayoutSection = "layout";
    public const string AppearanceSection = "appearance";
    public const string ShortcutsSection = "shortcuts";
    public const string LanguageSection = "language";
    public const string ReadingSection = "reading";
    public const string DisplayConversionSection = "displayConversion";
    public const string TraySection = "tray";

    /// <summary>閱讀窗格位置在設定檔中的數值；沒有字串轉換器的列舉以序數保存。</summary>
    public const int ReadingPaneRight = 0;
    public const int ReadingPaneBottom = 1;
    public const int ReadingPaneOff = 2;

    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Dictionary<string, object> _sections = new(StringComparer.Ordinal);

    /// <summary>
    /// 介面固定使用台灣繁體中文。端對端測試比對的是介面文字，不應該隨執行機器的系統語言而變；
    /// 截圖也因此總是呈現產品的主要語言。
    /// 台灣繁體顯示的第一次詢問視為已回答（維持不轉換）：有帳號的設定檔啟動時，通知列與版面不因這則詢問而改變；
    /// 詢問本身由呈現模型的測試驗證。
    /// </summary>
    public static ProfileSettings InChinese() =>
        new ProfileSettings()
            .With(LanguageSection, new { language = "TraditionalChinese" })
            .With(DisplayConversionSection, new { firstChoiceAsked = true });

    public ProfileSettings With(string section, object value)
    {
        _sections[section] = value;
        return this;
    }

    /// <summary>視窗位置與大小，單位與 WPF 相同（與螢幕縮放無關的裝置獨立單位）。</summary>
    public ProfileSettings Window(double left, double top, double width, double height) =>
        With(WindowSection, new { left, top, width, height, isMaximized = false });

    /// <summary>
    /// 不自動標已讀：閱讀區顯示討論串時不寫入任何郵件狀態。只驗證閱讀、不驗證郵件操作的旅程用它，
    /// 伺服器上因此不會出現任何寫入。
    /// </summary>
    public ProfileSettings ManualMarkRead() => With(ReadingSection, new { autoMarkRead = "Manual" });

    /// <summary>直接交給啟動選項的 <see cref="AppLaunchOptions.PrepareProfile"/>。</summary>
    public Action<string> Prepare => WriteTo;

    public void WriteTo(string profileDirectory)
    {
        JsonObject sections = [];
        foreach ((string name, object value) in _sections)
        {
            sections[name] = JsonSerializer.SerializeToNode(value, Options);
        }

        var root = new JsonObject { ["version"] = 1, ["sections"] = sections };
        File.WriteAllText(SettingsFile(profileDirectory), root.ToJsonString());
    }

    /// <summary>
    /// 讓這個設定檔在關閉主視窗時結束 MailDesk。產品的預設是縮到系統匣，測試關閉主視窗後行程會留著，
    /// 所以每次啟動前都補上這一項；要驗證縮到系統匣的測試自己把它改回來。
    /// </summary>
    /// <remarks>
    /// 已經有設定檔時只補 <see cref="TraySection"/> 中缺少的項目，其他設定保留；設定檔無法解析時不碰它
    /// （那是測試刻意寫入的損壞設定）。
    /// </remarks>
    public static void EnsureCloseExits(string profileDirectory)
    {
        string path = SettingsFile(profileDirectory);
        JsonObject root;
        if (File.Exists(path))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject parsed)
                {
                    return;
                }

                root = parsed;
            }
            catch (JsonException)
            {
                return;
            }
        }
        else
        {
            root = new JsonObject { ["version"] = 1 };
        }

        if (root["sections"] is not JsonObject sections)
        {
            sections = [];
            root["sections"] = sections;
        }

        if (sections[TraySection] is not JsonObject tray)
        {
            tray = [];
            sections[TraySection] = tray;
        }

        tray["closeMainWindow"] = "Exit";
        File.WriteAllText(path, root.ToJsonString());
    }

    /// <summary>讀回一個區段；區段不存在時回傳 <see langword="null"/>。</summary>
    public static JsonObject? Read(string profileDirectory, string section)
    {
        string path = SettingsFile(profileDirectory);
        if (!File.Exists(path))
        {
            return null;
        }

        JsonNode? root = JsonNode.Parse(File.ReadAllText(path));
        return root?["sections"]?[section] as JsonObject;
    }

    private static string SettingsFile(string profileDirectory) => Path.Combine(profileDirectory, "settings.json");
}
