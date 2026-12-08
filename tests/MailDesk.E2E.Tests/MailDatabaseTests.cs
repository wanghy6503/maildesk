using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Patterns;
using MailDesk.E2E.Tests.Harness;
using Microsoft.Data.Sqlite;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 外殼由郵件資料庫供應資料：以合成的一萬封郵件啟動、捲動清單載入後面的頁、開啟討論串，
/// 以及資料庫的版本比應用程式支援的新時不啟動、也不修改資料庫。
/// </summary>
public sealed class MailDatabaseTests
{
    [Fact]
    public void The_shell_lists_threads_from_a_synthetic_mail_database_scrolls_into_later_pages_and_opens_a_thread()
    {
        var build = Stopwatch.StartNew();
        var options = new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            PrepareProfile = directory =>
            {
                ProfileSettings.InChinese().Window(20, 20, 1440, 900).WriteTo(directory);
                SyntheticMailbox.Create(directory);
                build.Stop();
            },
        };

        using AppSession session = AppSession.Launch(options);
        TestContext.Current.TestOutputHelper?.WriteLine($"Synthetic database with {SyntheticMailbox.DefaultMessageCount} messages built in {build.Elapsed.TotalSeconds:0.0}s");
        var shell = new Shell(session);
        try
        {
            // 清單顯示資料庫中的討論串：最新的在最前面
            AutomationElement first = shell.Row(0);
            Assert.Contains(SyntheticMailbox.Subject(0), first.Name, StringComparison.Ordinal);
            Assert.Null(session.TryFindElement(ShellIds.ListEmpty, TimeSpan.FromSeconds(1)));

            // 資料夾窗格列出帳號與資料夾，有角色的資料夾以在地化的角色名稱顯示
            // 只看導覽項目：清單容器為每個資料項目另建一個同名的輔助節點
            AutomationElement folders = session.FindElement(ShellIds.FolderPane);
            string[] names = [.. folders.FindAllDescendants(condition => condition.ByClassName("NavItem")).Select(item => item.Properties.Name.ValueOrDefault ?? string.Empty)];
            // 跨帳號的寄件備份檢視之外，帳號的「Sent Items」資料夾也以「寄件備份」顯示
            Assert.True(names.Count(name => name == "寄件備份") == 2, "Folder pane items: " + string.Join(" | ", names.Where(name => name.Length > 0)));
            Assert.Contains(names, name => name.Contains("Projects", StringComparison.Ordinal));
            Assert.DoesNotContain(names, name => name.Contains("Sent Items", StringComparison.Ordinal));
            shell.Capture("synthetic-list");

            // 捲動到後面的頁：清單在捲動途中載入更多，可見範圍佔內容的比例變小
            IScrollPattern scroll = session.FindElement(ShellIds.ListRows).Patterns.Scroll.Pattern;
            double viewSizeAtStart = scroll.VerticalViewSize.Value;
            for (int step = 0; step < 400 && scroll.VerticalViewSize.Value > viewSizeAtStart * 0.4; step++)
            {
                scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.LargeIncrement);
            }

            Assert.True(
                scroll.VerticalViewSize.Value <= viewSizeAtStart * 0.4,
                $"The list did not load later pages while scrolling (view size {viewSizeAtStart:0.000} to {scroll.VerticalViewSize.Value:0.000}).");

            // 清單有虛擬化，只建立畫面附近的列：後面的頁載入的那一刻畫面還停在前面，捲到已載入內容的底部才看得到新載入的列
            scroll.SetScrollPercent(ScrollPatternConstants.NoScroll, 100);
            Shell.Settle();

            // 畫面上的列來自第三頁之後（一頁 50 個討論串），不是第一頁
            int deepest = shell.Rows()
                .Select(row => Regex.Match(row.Name, @"#(\d+)"))
                .Where(match => match.Success)
                .Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
                .DefaultIfEmpty(-1)
                .Max();
            Assert.True(deepest >= 100, $"The rows on screen after scrolling are from thread #{deepest}, not from later pages.");
            shell.Capture("synthetic-list-scrolled");

            // 回到開頭開啟最新的討論串：閱讀區顯示它的主旨與郵件
            scroll.SetScrollPercent(ScrollPatternConstants.NoScroll, 0);
            Shell.Settle();
            shell.SelectRow(0);
            AutomationElement subject = shell.WaitForThread();
            Assert.Equal(SyntheticMailbox.Subject(0), subject.Name);
            AutomationElement page = session.FindElement(ShellIds.ReadingPage);
            Assert.True(
                Wait.UntilTrue(() => page.FindFirstDescendant(condition => condition.ByName(SyntheticMailbox.Body(0))) is not null, AppSession.DefaultFindTimeout),
                "The reading pane did not show the body of the newest message.");
            shell.Capture("synthetic-thread");

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("synthetic-mailbox");
            throw;
        }
    }

    [Fact]
    public void A_mail_database_newer_than_the_application_stops_the_launch_and_is_left_untouched()
    {
        string profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.E2E", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profileDirectory);
        string database = Path.Combine(profileDirectory, "mail.db");
        try
        {
            // 由較新的版本寫入過的資料庫：schema 版本遠大於這個版本支援的
            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE future (id INTEGER PRIMARY KEY); PRAGMA user_version = 9999;";
                command.ExecuteNonQuery();
            }

            SqliteConnection.ClearAllPools();
            byte[] before = SHA256.HashData(File.ReadAllBytes(database));
            DateTime modified = File.GetLastWriteTimeUtc(database);

            (int exitCode, _) = AppSession.RunToExit(["--profile", profileDirectory], TimeSpan.FromSeconds(30));

            Assert.Equal(1, exitCode);
            Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(database)));
            Assert.Equal(modified, File.GetLastWriteTimeUtc(database));
            Assert.False(File.Exists(database + "-wal") && new FileInfo(database + "-wal").Length > 0, "The launch left a write-ahead log next to the newer database.");
            Assert.False(Directory.Exists(Path.Combine(profileDirectory, "backups")), "The launch backed up a database it must not migrate.");
            string log = string.Concat(Directory.GetFiles(Path.Combine(profileDirectory, "logs"), "maildesk-*.log").Select(File.ReadAllText));
            Assert.Contains("[FTL]", log, StringComparison.Ordinal);
            Assert.Contains("mail database could not be opened or migrated", log, StringComparison.Ordinal);
            Assert.Contains("schema version 9999", log, StringComparison.Ordinal);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(profileDirectory, recursive: true);
        }
    }
}
