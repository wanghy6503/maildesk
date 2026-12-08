using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 以台灣繁體中文、英文與假語系各啟動一次範例資料（隔離的設定檔），擷取主視窗與設定中心的畫面供審查，
/// 並以 UI Automation 讀出外殼的文字：假語系下外殼的文字都要有方括號（經過資源檔），英文下外殼沒有中文、
/// 清單的時間是英文的格式。郵件清單、資料夾樹與閱讀頁的內容是範例資料，不在檢查範圍內。
/// 截圖只擷取受測視窗自己的畫面；不需要前景，也不送出任何鍵盤或滑鼠輸入。
/// </summary>
public sealed partial class LocalizationScreenshotTests
{
    [Fact]
    public void The_traditional_chinese_interface_is_captured() =>
        Run("zh-tw", ProfileSettings.InChinese(), [], texts => Assert.Contains(texts, text => ContainsCjk(text.Name)));

    [Fact]
    public void The_english_interface_has_no_chinese_outside_the_mail_content_and_shows_english_list_times()
    {
        var settings = new ProfileSettings()
            .With(ProfileSettings.LanguageSection, new { language = "English" })
            .With(ProfileSettings.DisplayConversionSection, new { firstChoiceAsked = true });
        Run("en", settings, [], texts =>
        {
            string[] chinese = [.. texts.Where(text => !text.IsContent && ContainsCjk(text.Name)).Select(text => text.ToString())];
            Assert.True(chinese.Length == 0, "Chinese text in the English interface:" + Environment.NewLine + string.Join(Environment.NewLine, chinese));
        },
        shell =>
        {
            // 清單列的完整時間依介面文化：英文介面是英文的星期與月份（例如 Tuesday, December 8, 2026），
            // 不是中文的「星期二」；主旨等郵件內容中的中文日期不在檢查範圍內
            string[] rows = [.. shell.Rows().Select(row => row.Name)];
            Assert.NotEmpty(rows);
            string[] chineseTimes = [.. rows.Where(name => name.Contains("星期", StringComparison.Ordinal) || !EnglishFullTime().IsMatch(name))];
            Assert.True(chineseTimes.Length == 0, "List rows without an English full time in the English interface:" + Environment.NewLine + string.Join(Environment.NewLine, chineseTimes));
        });
    }

    [Fact]
    public void Every_interface_text_in_the_pseudo_locale_comes_from_a_resource_file() =>
        Run("pseudo", ProfileSettings.InChinese(), ["--pseudo-locale"], texts =>
        {
            string[] plain = [.. texts.Where(text => !text.IsContent && text.Name.Any(char.IsLetter) && !text.Name.Contains('[', StringComparison.Ordinal)).Select(text => text.ToString())];
            Assert.True(plain.Length == 0, "Interface text without pseudo-locale brackets (not from a resource file):" + Environment.NewLine + string.Join(Environment.NewLine, plain.Distinct()));
        });

    private static void Run(string name, ProfileSettings settings, string[] extra, Action<List<ShownText>> check, Action<Shell>? checkShell = null)
    {
        var options = new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            ExtraArguments = ["--sample-data", .. extra],
            PrepareProfile = settings.Window(20, 20, 1280, 860).Prepare,
        };
        using AppSession session = AppSession.Launch(options);
        var shell = new Shell(session);
        try
        {
            shell.SelectRow(0);
            shell.WaitForThread();
            shell.WaitForReadingContent();
            Assert.True(File.Exists(shell.Capture($"main-{name}")));
            List<ShownText> texts = Texts(session.MainWindow);
            checkShell?.Invoke(shell);

            if (OpenSettingsCenter(shell) is { } center)
            {
                Shell.Settle();
                Assert.True(File.Exists(session.CaptureScreenshot($"settings-{name}", center)));
                texts.AddRange(Texts(center));
                shell.CloseSettingsCenter();
            }

            // 讀到的文字與截圖放在一起，審查截圖時可以對照
            string directory = Path.Combine(BuildOutput.ScreenshotDirectory, nameof(LocalizationScreenshotTests));
            Directory.CreateDirectory(directory);
            File.WriteAllLines(Path.Combine(directory, $"texts-{name}.txt"), texts.Select(text => text.ToString()));
            check(texts);
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot(name);
            throw;
        }
    }

    /// <summary>
    /// 開啟設定中心。快速設定的飛出視窗在主視窗不是作用中的視窗時會立即收起（測試不把視窗帶到前景），
    /// 所以最多試三次；都沒有開啟時這次只留下主視窗的截圖與文字，回傳 <see langword="null"/>。
    /// </summary>
    private static AutomationElement? OpenSettingsCenter(Shell shell)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return shell.OpenSettingsCenter();
            }
            catch (TimeoutException)
            {
                Shell.Settle();
            }
        }

        return null;
    }

    [GeneratedRegex(@"(Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday), (January|February|March|April|May|June|July|August|September|October|November|December) \d{1,2}, \d{4}", RegexOptions.CultureInvariant)]
    private static partial Regex EnglishFullTime();

    /// <summary>
    /// 一個視窗中所有有名稱的元素。清單項目、樹狀項目與網頁文件之下的是內容（範例郵件、資料夾名稱、閱讀頁），標為內容。
    /// </summary>
    /// <summary>不在清單、樹狀或網頁文件之下、卻顯示郵件內容的元素：閱讀窗格標頭中的討論串主旨。</summary>
    private static readonly HashSet<string> ContentIds = new(StringComparer.Ordinal) { "MailDesk.ReadingPane.Subject" };

    private static List<ShownText> Texts(AutomationElement root)
    {
        List<ShownText> texts = [];
        Walk(root, isContent: false, texts);
        return texts;
    }

    private static void Walk(AutomationElement element, bool isContent, List<ShownText> texts)
    {
        foreach (AutomationElement child in element.FindAllChildren())
        {
            ControlType type = child.Properties.ControlType.ValueOrDefault;
            string automationId = child.Properties.AutomationId.ValueOrDefault ?? string.Empty;
            bool content = isContent || type is ControlType.ListItem or ControlType.TreeItem or ControlType.DataItem or ControlType.Document
                || ContentIds.Contains(automationId);
            string itemName = child.Properties.Name.ValueOrDefault ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(itemName))
            {
                texts.Add(new ShownText(type, automationId, itemName, content));
            }

            Walk(child, content, texts);
        }
    }

    private static bool ContainsCjk(string text) => text.Any(character => character is >= '\u3000' and <= '\u9FFF' or >= '\uFF00' and <= '\uFFEF');

    private sealed record ShownText(ControlType Type, string AutomationId, string Name, bool IsContent)
    {
        public override string ToString() => $"{(IsContent ? "content " : string.Empty)}{Type} {AutomationId}: {Name}";
    }
}
