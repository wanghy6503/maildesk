using System.Drawing;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.SettingsCenter;

/// <summary>
/// 設定中心：Ctrl+, 開啟、搜尋「主題」前往外觀頁、改為深色時主視窗立即套用（需要真正的鍵盤輸入與前景，明確執行）；
/// 以及不需要前景的逐頁巡覽：依設定中心列出的分類與頁面（就是登錄的頁面，不寫死）逐一切換，
/// 每一頁的檢視都載入、內容出現在 UI Automation 樹中，程序沒有結束。
/// </summary>
/// <remarks>巡覽只使用 UI Automation 的叫用與選取，不送出鍵盤或滑鼠輸入、不把視窗帶到前景；截圖只擷取受測視窗自己的畫面。</remarks>
public sealed class SettingsCenterJourneyTests
{
    private const ushort Comma = 0xBC;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(3);

    private static AppLaunchOptions Options(bool sampleData) => new()
    {
        Theme = AppTheme.Light,
        ExtraArguments = sampleData ? ["--sample-data"] : [],
        PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare,
    };

    [Fact(Explicit = true)]
    public void Ctrl_comma_opens_the_settings_center_searching_for_theme_leads_to_the_appearance_page_and_dark_applies_to_the_main_window_at_once()
    {
        using AppSession session = AppSession.Launch(Options(sampleData: true));
        var shell = new Shell(session);
        try
        {
            // 清單擁有焦點（閱讀區擁有焦點時 Ctrl+, 是上一個討論串）
            shell.SelectRow(0);
            if (!KeyboardInput.TryBringToForeground(session.MainWindowHandle, ForegroundTimeout))
            {
                Assert.Skip("Not verified: the window under test could not be brought to the foreground; no keys were sent.");
            }

            for (int i = 0; i < 6 && shell.FocusedRegion() != "List"; i++)
            {
                KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.F6);
            }

            Assert.Equal("List", shell.FocusedRegion());
            KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Control, Comma);
            session.FindElement(ShellIds.SettingsCenter, Timeout);

            // 搜尋「主題」：結果列出外觀頁的主題，選擇後切到外觀與版面
            session.FindElement(ShellIds.SettingsCenterSearch).Patterns.Value.Pattern.SetValue("主題");
            session.FindElement("MailDesk.SettingsCenter.Result.appearance.theme", Timeout).Patterns.Invoke.Pattern.Invoke();
            AutomationElement category = session.FindElement("MailDesk.SettingsCenter.Category.AppearanceAndLayout");
            Assert.True(Wait.UntilTrue(() => category.Patterns.SelectionItem.Pattern.IsSelected.Value, Timeout), "The appearance category was not shown.");

            // 以啟動參數指定了淺色：頁面說明這一點；改為深色之後主視窗立即變暗，設定檔保存了深色
            Assert.NotNull(session.TryFindElement("MailDesk.Settings.Appearance.ThemeOverride", Timeout));
            shell.ChooseInComboBox("MailDesk.Settings.Appearance.Theme", "深色");
            Shell.Settle();
            shell.Capture("settings-center-dark", ShellIds.SettingsCenter);
            Assert.True(MainWindowLuminance(session, "settings-center-dark-main") < 90, "The main window did not turn dark.");
            Assert.Equal("Dark", ProfileSettings.Read(session.ProfileDirectory, "appearance")?["theme"]?.GetValue<string>());

            // 快速設定也立即顯示深色
            shell.CloseSettingsCenter();
            shell.OpenSettingsFlyout();
            Assert.Equal("深色", shell.SelectedName(ShellIds.SettingsTheme));
            shell.CloseSettingsFlyout();

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("settings-center-theme");
            throw;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_listed_category_and_page_loads_its_view_without_ending_the_process(bool sampleData)
    {
        using AppSession session = AppSession.Launch(Options(sampleData));
        var shell = new Shell(session);
        List<string> visited = [];
        try
        {
            shell.OpenSettingsCenter();
            AutomationElement categories = session.FindElement(ShellIds.SettingsCenterCategories);
            string[] categoryIds = [.. categories.FindAllChildren(condition => condition.ByControlType(ControlType.ListItem))
                .Select(item => item.Properties.AutomationId.ValueOrDefault ?? string.Empty)];
            Assert.Equal(11, categoryIds.Length);
            Assert.All(categoryIds, id => Assert.StartsWith("MailDesk.SettingsCenter.Category.", id, StringComparison.Ordinal));
            Assert.All(categories.FindAllChildren(condition => condition.ByControlType(ControlType.ListItem)), item => Assert.False(string.IsNullOrWhiteSpace(item.Name)));

            foreach (string categoryId in categoryIds)
            {
                string category = categoryId["MailDesk.SettingsCenter.Category.".Length..];
                shell.ShowSettingsCategory(category);
                string[] pageIds = PageIds(session);
                if (pageIds.Length == 0)
                {
                    // 只有一個頁面時沒有頁面清單；沒有頁面時顯示說明
                    AssertContentShown(session, category);
                    visited.Add(category);
                    continue;
                }

                foreach (string pageId in pageIds)
                {
                    shell.ShowSettingsPage(pageId["MailDesk.SettingsCenter.Page.".Length..]);
                    AssertContentShown(session, pageId);
                    visited.Add(pageId);
                }
            }

            TestContext.Current.TestOutputHelper?.WriteLine("Visited: " + string.Join(", ", visited));
            shell.CloseSettingsCenter();
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot(sampleData ? "settings-center-pages-sample" : "settings-center-pages");
            throw;
        }
    }

    /// <summary>目前分類的頁面清單（分類只有一個頁面時清單不顯示，傳回空的）。</summary>
    private static string[] PageIds(AppSession session)
    {
        if (session.TryFindElement(ShellIds.SettingsCenterPages, TimeSpan.FromMilliseconds(500)) is not { } list
            || list.Properties.IsOffscreen.ValueOrDefault)
        {
            return [];
        }

        return [.. list.FindAllChildren(condition => condition.ByControlType(ControlType.ListItem))
            .Select(item => item.Properties.AutomationId.ValueOrDefault ?? string.Empty)
            .Where(id => id.StartsWith("MailDesk.SettingsCenter.Page.", StringComparison.Ordinal))];
    }

    /// <summary>
    /// 沒有頁面的分類顯示說明；其他分類的內容區域有頁面本身的元素（文字或控制項，不算捲軸的按鈕與滑桿），而且程序仍在執行。
    /// </summary>
    private static void AssertContentShown(AppSession session, string what)
    {
        AutomationElement content = session.FindElement("MailDesk.SettingsCenter.Content");
        bool shown = Wait.UntilTrue(
            () => session.TryFindElement("MailDesk.SettingsCenter.EmptyCategory", TimeSpan.FromMilliseconds(200)) is not null
                || content.FindAllDescendants().Any(element =>
                    element.ControlType is ControlType.Text or ControlType.CheckBox or ControlType.ComboBox or ControlType.Edit or ControlType.RadioButton or ControlType.List or ControlType.Hyperlink),
            Timeout);
        Assert.True(shown, $"'{what}' showed nothing in the settings center.");
        Assert.False(session.WaitForExit(TimeSpan.Zero), $"MailDesk ended while showing '{what}'.");
    }

    private static double MainWindowLuminance(AppSession session, string screenshotName)
    {
        string path = session.CaptureScreenshot(screenshotName);
        using var bitmap = new Bitmap(path);

        // 導覽軌的背景：不受清單與閱讀區的內容影響
        Color rail = bitmap.GetPixel(12, bitmap.Height / 2);
        return (0.2126 * rail.R) + (0.7152 * rail.G) + (0.0722 * rail.B);
    }
}
