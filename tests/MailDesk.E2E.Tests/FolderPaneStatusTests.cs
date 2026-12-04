using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 接上真實的郵件資料庫之後，資料夾窗格的帳號節點顯示同步狀態與可以執行的動作；
/// 沒有任何帳號的設定檔則顯示清單的空狀態。截圖只擷取受測視窗自己的畫面。
/// </summary>
public sealed class FolderPaneStatusTests
{
    /// <summary>合成的帳號沒有連線設定，同步執行者因此停在「需要設定」。</summary>
    private const string NeedsSetupMessage = "找不到可用的連線設定，需要重新設定這個帳號。";

    private const string ReconfigureAction = "重新設定";

    // 畫面只需要幾列郵件；合成一萬封在這個測試裡沒有用處，只會拖長啟動
    private const int MessageCount = 120;

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void An_account_without_connection_settings_shows_that_it_needs_to_be_set_up(AppTheme theme)
    {
        string suffix = theme.ToString().ToLowerInvariant();
        var options = new AppLaunchOptions
        {
            Theme = theme,
            PrepareProfile = directory =>
            {
                ProfileSettings.InChinese().Window(20, 20, 1440, 900).WriteTo(directory);
                SyntheticMailbox.Create(directory, MessageCount);
            },
        };

        using AppSession session = AppSession.Launch(options);
        var shell = new Shell(session);
        try
        {
            // 帳號節點與它的資料夾樹正常顯示，清單也有郵件
            AutomationElement folders = session.FindElement(ShellIds.FolderPane);
            string[] names = [.. folders.FindAllDescendants().Select(item => item.Properties.Name.ValueOrDefault ?? string.Empty)];
            Assert.Contains(names, name => name.StartsWith(SyntheticMailbox.AccountName, StringComparison.Ordinal));
            Assert.Null(session.TryFindElement(ShellIds.ListEmpty, TimeSpan.FromSeconds(1)));
            Assert.Contains(SyntheticMailbox.Subject(0), shell.Row(0).Name, StringComparison.Ordinal);

            // 狀態圖示出現，它的輔助名稱就是狀態的說明
            AutomationElement status = session.FindElement(ShellIds.AccountStatus);
            Assert.True(
                Wait.UntilTrue(() => status.Name == NeedsSetupMessage, TimeSpan.FromSeconds(20)),
                $"The account status button showed '{status.Name}' instead of the needs-setup message.");

            // 按下狀態圖示顯示說明與可以執行的動作。彈出層在視窗失去作用中狀態時會自行收起（桌面上有其他程式在用時隨時可能），
            // 所以讀不到時重新開啟，最多三次
            string? message = null;
            string[]? texts = null;
            for (int attempt = 0; attempt < 3 && texts is null; attempt++)
            {
                status.Patterns.Invoke.Pattern.Invoke();
                if (session.TryFindElement(ShellIds.AccountStatusMessage, TimeSpan.FromSeconds(3)) is { } shown
                    && session.TryFindElement(ShellIds.AccountStatusActions, TimeSpan.FromSeconds(1)) is { } actions)
                {
                    message = shown.Name;
                    texts = [.. actions.FindAllDescendants().Select(item => item.Properties.Name.ValueOrDefault ?? string.Empty)];
                }
            }

            Assert.Equal(NeedsSetupMessage, message);
            Assert.Contains(ReconfigureAction, texts ?? [], StringComparer.Ordinal);

            // 還開著時再按一次收起彈出層；彈出層是自己的最上層視窗，留著它會擋住視窗關閉。已經自行收起時再按反而會打開它
            if (session.TryFindElement(ShellIds.AccountStatusMessage, TimeSpan.FromMilliseconds(200)) is not null)
            {
                status.Patterns.Invoke.Pattern.Invoke();
            }

            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(ShellIds.AccountStatusMessage, TimeSpan.FromMilliseconds(200)) is null, TimeSpan.FromSeconds(5)),
                "The account status popup stayed open after its icon was invoked again.");

            string path = shell.Capture($"account-status-{suffix}");
            Assert.True(File.Exists(path), $"Screenshot {path} was not written.");
            TestContext.Current.TestOutputHelper?.WriteLine(path);

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot($"account-status-{suffix}");
            throw;
        }
    }

    [Fact]
    public void A_clean_profile_shows_the_list_empty_state_for_having_no_account()
    {
        var options = new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare,
        };

        using AppSession session = AppSession.Launch(options);
        var shell = new Shell(session);
        try
        {
            AutomationElement empty = session.FindElement(ShellIds.ListEmpty);
            Assert.Contains("尚未新增帳號", empty.Name, StringComparison.Ordinal);
            Assert.Null(session.TryFindElement(ShellIds.AccountStatus, TimeSpan.FromSeconds(1)));

            // 空狀態的主要按鈕與資料夾窗格底部的入口都還在
            Assert.NotNull(session.FindElement("MailDesk.FolderPane.AddAccount"));

            string path = shell.Capture("no-account-empty-state");
            Assert.True(File.Exists(path), $"Screenshot {path} was not written.");
            TestContext.Current.TestOutputHelper?.WriteLine(path);

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("no-account-empty-state");
            throw;
        }
    }
}
