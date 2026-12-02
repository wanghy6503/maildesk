using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>版面偏好在同一個設定檔目錄重新啟動之後維持不變。</summary>
public sealed class ShellLayoutTests
{
    private const double FolderWidth = 300;
    private const double ListWidth = 500;

    // 分隔線的變更經過短暫的延遲才寫進設定，等它完成再關閉
    private static readonly TimeSpan CommitDelay = TimeSpan.FromMilliseconds(800);

    private static AppLaunchOptions Launch(bool prepareProfile) => new()
    {
        Theme = AppTheme.Light,
        ExtraArguments = ["--sample-data"],
        PrepareProfile = prepareProfile
            ? ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare
            : null,
    };

    [Fact]
    public void The_reading_pane_position_and_the_pane_widths_are_the_same_after_a_restart()
    {
        AppSession? second = null;
        using AppSession first = AppSession.Launch(Launch(prepareProfile: true));
        try
        {
            var shell = new Shell(first);
            shell.SelectRow(0);

            // 清單與閱讀之間的垂直分隔線只在閱讀窗格位於右側時存在，因此先調整寬度再換位置
            shell.SetSplitter(ShellIds.FolderSplitter, FolderWidth);
            shell.SetSplitter(ShellIds.ListSplitter, ListWidth);
            Assert.Equal(FolderWidth, shell.GetSplitter(ShellIds.FolderSplitter));
            Thread.Sleep(CommitDelay);

            shell.InvokeMenuCommand(ShellIds.ViewOptions, ShellIds.ReadingPaneBottom);
            Thread.Sleep(CommitDelay);

            Assert.Equal(0, first.Close());

            second = first.Relaunch(Launch(prepareProfile: false));
            var restored = new Shell(second);

            // 閱讀窗格在下方時，清單與閱讀之間是水平的分隔線；在右側時它不存在
            Assert.NotNull(second.FindElement(ShellIds.ReadingSplitter));
            Assert.Null(second.TryFindElement(ShellIds.ListSplitter, TimeSpan.FromSeconds(1)));
            Assert.Equal(FolderWidth, restored.GetSplitter(ShellIds.FolderSplitter));
            restored.Capture("restored-layout");

            // 清單窗格的寬度只有在閱讀窗格回到右側時才看得到，換回去確認它也保留了
            restored.InvokeMenuCommand(ShellIds.ViewOptions, ShellIds.ReadingPaneRight);
            Assert.Equal(ListWidth, restored.GetSplitter(ShellIds.ListSplitter));
            Assert.Equal(0, second.Close());
        }
        catch
        {
            first.TryCaptureDiagnosticScreenshot("restored-layout");
            throw;
        }
        finally
        {
            second?.Dispose();
        }
    }

    [Fact]
    public void A_custom_shortcut_written_into_the_settings_is_in_effect_after_a_restart()
    {
        // 把「快捷鍵速查」改綁到 F9，並確認速查畫面上顯示的就是這個綁定
        var options = new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            ExtraArguments = ["--sample-data"],
            PrepareProfile = ProfileSettings.InChinese()
                .Window(20, 20, 1440, 900)
                .With(ProfileSettings.ShortcutsSection, new
                {
                    template = "Outlook",
                    customBindings = new Dictionary<string, string[]> { [ShellIds.ShowShortcuts] = ["F9"] },
                })
                .Prepare,
        };

        using AppSession session = AppSession.Launch(options);
        var shell = new Shell(session);
        try
        {
            shell.InvokeMenuCommand(ShellIds.More, ShellIds.ShowShortcuts);
            session.FindElement(ShellIds.ShortcutHelp);

            // 速查列出的是目前生效的綁定：自訂的 F9 取代了範本原本的 Ctrl+/
            string listed = shell.ShortcutHelpText();
            Assert.Contains("F9", listed, StringComparison.Ordinal);
            Assert.DoesNotContain("Ctrl+/", listed, StringComparison.Ordinal);

            shell.Capture("custom-shortcut", ShellIds.ShortcutHelp);
            shell.CloseOverlay(ShellIds.ShortcutHelpClose, ShellIds.ShortcutHelp);

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("custom-shortcut");
            throw;
        }
    }
}
