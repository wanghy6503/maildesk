using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>外殼在兩種資料狀態下的啟動：內建的範例資料，以及沒有任何帳號。</summary>
public sealed class ShellStartupTests
{
    private static AppLaunchOptions SampleData(params string[] extra) => new()
    {
        Theme = AppTheme.Light,
        ExtraArguments = ["--sample-data", .. extra],
        PrepareProfile = ProfileSettings.InChinese().Prepare,
    };

    [Fact]
    public void With_sample_data_the_list_shows_mail_and_the_status_bar_says_so()
    {
        using AppSession session = AppSession.Launch(SampleData());
        var shell = new Shell(session);
        try
        {
            Assert.NotEmpty(shell.Rows());
            Assert.Null(session.TryFindElement(ShellIds.ListEmpty, TimeSpan.FromSeconds(1)));

            // 資料夾窗格列出範例資料的跨帳號項目與帳號
            AutomationElement folders = session.FindElement(ShellIds.FolderPane);
            Assert.NotEmpty(folders.FindAllDescendants(condition => condition.ByControlType(FlaUI.Core.Definitions.ControlType.TreeItem)));

            // 還沒有選取時閱讀區是空狀態
            Assert.NotNull(session.FindElement(ShellIds.ReadingEmpty));

            Assert.Contains("範例資料", shell.StatusText(), StringComparison.Ordinal);
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("sample-data");
            throw;
        }
    }

    [Fact]
    public void Selecting_a_thread_shows_it_in_the_reading_pane()
    {
        using AppSession session = AppSession.Launch(SampleData());
        var shell = new Shell(session);
        try
        {
            shell.SelectRow(0);

            AutomationElement subject = shell.WaitForThread();
            Assert.False(string.IsNullOrWhiteSpace(subject.Name));
            Assert.Null(session.TryFindElement(ShellIds.ReadingEmpty, TimeSpan.FromSeconds(1)));
            Assert.NotNull(session.FindElement(ShellIds.ReadingPage));

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("selected-thread");
            throw;
        }
    }

    [Fact]
    public void Selecting_a_second_thread_shows_the_batch_panel()
    {
        using AppSession session = AppSession.Launch(SampleData());
        var shell = new Shell(session);
        try
        {
            shell.SelectRow(0);
            shell.AddRowToSelection(1);

            Assert.NotNull(session.FindElement(ShellIds.ReadingBatch));
            Assert.Null(session.TryFindElement(ShellIds.ReadingSubject, TimeSpan.FromSeconds(1)));

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("batch-panel");
            throw;
        }
    }

    [Fact]
    public void Without_sample_data_the_list_and_the_reading_pane_show_the_no_account_empty_state()
    {
        using AppSession session = AppSession.Launch(new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            PrepareProfile = ProfileSettings.InChinese().Prepare,
        });
        var shell = new Shell(session);
        try
        {
            Assert.NotNull(session.FindElement(ShellIds.ListEmpty));
            Assert.Empty(shell.Rows());
            Assert.NotNull(session.FindElement(ShellIds.ReadingEmpty));

            Assert.Contains("尚未新增帳號", shell.StatusText(), StringComparison.Ordinal);
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("no-accounts");
            throw;
        }
    }

    [Fact]
    public void A_settings_file_that_cannot_be_read_is_reported_in_the_notification_bar()
    {
        var options = new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            ExtraArguments = ["--sample-data"],
            PrepareProfile = directory => File.WriteAllText(Path.Combine(directory, "settings.json"), "{ this is not json"),
        };

        using AppSession session = AppSession.Launch(options);
        try
        {
            // 通知列只在有通知時出現；它的關閉按鈕因此代表「通知列正在顯示」
            Assert.NotNull(session.FindElement(ShellIds.NotificationDismiss));

            // 設定檔改用預設值，關閉主視窗的預設行為是縮到系統匣：行程照常執行，結束由工作階段的釋放終止
            session.CloseMainWindow();
            Assert.False(session.WaitForExit(TimeSpan.FromSeconds(3)), "With default settings, closing the main window keeps MailDesk running in the tray.");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("settings-recovery");
            throw;
        }
    }
}
