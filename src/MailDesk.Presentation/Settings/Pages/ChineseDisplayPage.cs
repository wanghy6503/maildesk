using MailDesk.Presentation.Conversion;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Settings.Pages;

/// <summary>
/// 設定中心「閱讀與中文顯示」的「中文顯示」頁：直接承載既有的台灣繁體顯示設定（全域模式、保護詞與轉換引擎的狀態）。
/// 那個呈現模型是整個應用程式共用的（帳號節點的選單也經由它），由它的擁有者釋放，這個頁面不釋放它。
/// </summary>
public sealed class ChineseDisplayPage : SettingsPage
{
    public const string PageId = "chineseDisplay";

    public const string ModeItem = "mode";
    public const string ProtectedTermsItem = "protectedTerms";

    /// <param name="settings">共用的台灣繁體顯示設定。</param>
    public ChineseDisplayPage(ChineseDisplaySettingsViewModel settings)
        : base(null, null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Settings = settings;
    }

    /// <summary>分類「閱讀與中文顯示」、順序 200。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.ReadingAndChineseDisplay,
        200,
        () => SettingsStrings.Get("ChineseDisplay.Page"),
        () =>
        [
            Entry(ModeItem, "ChineseDisplay.Mode"),
            Entry(ProtectedTermsItem, "ChineseDisplay.Terms"),
        ]);

    public override string Id => PageId;

    /// <summary>承載的台灣繁體顯示設定（檢視的資料內容）。</summary>
    public ChineseDisplaySettingsViewModel Settings { get; }
}
