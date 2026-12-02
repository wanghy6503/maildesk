using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 需要真正的鍵盤輸入，因此也需要受測視窗在前景。按鍵送到系統的輸入佇列，
/// 在有人使用的桌面上執行會打斷對方，所以整個類別標為明確執行（<c>--explicit only</c>），
/// 預設的檢查不會執行它。每送出一個按鍵之前都確認前景視窗仍然是受測視窗；
/// 不是的時候立刻停止，並把結果標為無法驗證，而不是通過。
/// </summary>
public sealed class ShellKeyboardTests
{
    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(3);

    private static AppLaunchOptions Options() => new()
    {
        Theme = AppTheme.Light,
        ExtraArguments = ["--sample-data"],
        PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare,
    };

    [Fact(Explicit = true)]
    public void Pressing_F6_visits_every_visible_region_once_and_returns_to_the_first()
    {
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            shell.SelectRow(0);
            shell.WaitForThread();
            RequireForeground(session);

            string start = shell.FocusedRegion();
            List<string> visited = [start];
            for (int i = 0; i < 6; i++)
            {
                KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.F6);
                visited.Add(shell.FocusedRegion());
            }

            // 六個可見的區域：標題列搜尋、命令列、導覽、清單、閱讀、狀態列
            string[] expected = ["TitleSearch", "CommandBar", "Navigation", "List", "Reading", "StatusBar"];
            Assert.Equal(expected.Length, visited[..^1].Distinct(StringComparer.Ordinal).Count());
            Assert.Equal([.. expected.Order(StringComparer.Ordinal)], [.. visited[..^1].Order(StringComparer.Ordinal)]);
            Assert.Equal(start, visited[^1]);

            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("region-cycle");
            throw;
        }
    }

    [Fact(Explicit = true)]
    public void The_arrow_keys_move_the_selection_once_the_list_has_keyboard_focus()
    {
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            shell.SelectRow(0);
            string first = shell.WaitForThread().Name;
            RequireForeground(session);

            // 走到清單區域，再以方向鍵換到下一個討論串
            for (int i = 0; i < 6 && shell.FocusedRegion() != "List"; i++)
            {
                KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.F6);
            }

            Assert.Equal("List", shell.FocusedRegion());

            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Down);

            Assert.NotEqual(first, shell.WaitForThread().Name);
            Assert.Equal("List", shell.FocusedRegion());

            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("list-keyboard");
            throw;
        }
    }

    [Fact(Explicit = true)]
    public void Escape_closes_the_command_palette_and_the_web_content_comes_back()
    {
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            shell.SelectRow(0);
            shell.WaitForThread();
            RequireForeground(session);

            shell.InvokeMenuCommand(ShellIds.More, ShellIds.CommandPaletteCommand);
            session.FindElement(ShellIds.CommandPalette);
            shell.Capture("palette-before-escape");

            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Escape);

            Assert.Null(session.TryFindElement(ShellIds.CommandPalette, TimeSpan.FromSeconds(2)));
            Assert.NotNull(session.FindElement(ShellIds.ReadingPage));
            shell.Capture("palette-after-escape");

            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("palette-escape");
            throw;
        }
    }

    /// <summary>
    /// 把受測視窗帶到前景；系統拒絕時不送出任何按鍵，把結果標為無法驗證。
    /// 這是整個類別唯一一次主動要求前景。
    /// </summary>
    private static void RequireForeground(AppSession session)
    {
        if (!KeyboardInput.TryBringToForeground(session.MainWindowHandle, ForegroundTimeout))
        {
            throw new ForegroundLostException(
                "The window under test could not be brought to the foreground; the keyboard tour was not run.");
        }
    }
}
