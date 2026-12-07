using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Data.Sqlite;

namespace MailDesk.E2E.Tests.Windows;

/// <summary>
/// 多視窗的狀態，對真實的 IMAP 伺服器（Dovecot），需要 Docker：同類視窗錯開、最後關閉的位置在下次開啟時還原，
/// 以及結束 MailDesk 時所有視窗關閉、撰寫中的變更先保存。
/// 只使用 UI Automation 的叫用、數值與視窗樣式，不送出鍵盤或滑鼠輸入，也不把視窗帶到前景；
/// 產品開啟視窗時自己要求作用中，是產品的行為。
/// </summary>
public sealed partial class MultiWindowJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string ReaderWindowId = "MailDesk.ReaderWindow";
    private const string ComposeWindowId = "MailDesk.ComposeWindow";
    private const string OpenInNewWindow = "reading.openInNewWindow";
    private const double CascadeStep = 24;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task W01_two_reading_windows_and_a_compose_window_are_offset_and_reopen_where_they_were_last_closed()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("w01", "多視窗", account, 2), _cancellationToken);
        }

        string first = OperationJourneyTests.Subject("多視窗", 1);
        string second = OperationJourneyTests.Subject("多視窗", 2);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "多視窗", dovecot.Server.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [second, first]);

            // 1. 兩個閱讀視窗：第二個相對於第一個往右下錯開 24（依所在螢幕的縮放換算）
            AutomationElement readerA = OpenInWindow(session, shell, first, expectedCount: 1);
            Rectangle a = readerA.BoundingRectangle;
            AutomationElement readerB = OpenInWindow(session, shell, second, expectedCount: 2);
            Rectangle b = readerB.BoundingRectangle;
            AssertOffsetOrTopLeft(readerA, a, b);

            // 2. 一個撰寫視窗：不與閱讀視窗錯開（不同類），開在自己的位置
            AutomationElement compose = OpenCompose(session, "someone@example.org");
            Rectangle c = compose.BoundingRectangle;
            session.CaptureScreenshot("w01-three-windows", compose);

            // 3. 先關 B 再關 A：最後關閉的是 A，下一個閱讀視窗開在 A 的位置；撰寫視窗沒有修改，關閉時草稿被刪除
            Close(session, readerB, ReaderWindowId, remaining: 1);
            Close(session, readerA, ReaderWindowId, remaining: 0);
            Close(session, compose, ComposeWindowId, remaining: 0);

            AutomationElement reopened = OpenInWindow(session, shell, second, expectedCount: 1);
            AssertSameBounds(a, reopened.BoundingRectangle, "The reading window did not reopen where the last one was closed.");
            AutomationElement reopenedCompose = OpenCompose(session, "someone@example.org");
            AssertSameBounds(c, reopenedCompose.BoundingRectangle, "The compose window did not reopen where it was closed.");

            Close(session, reopenedCompose, ComposeWindowId, remaining: 0);
            Assert.Equal(0, session.Close());

            // 設定檔的每個區段都在最上層的 sections 之下
            using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(session.ProfileDirectory, "settings.json")));
            JsonElement sections = settings.RootElement.GetProperty("sections");
            Assert.True(sections.TryGetProperty("readerWindow", out _), "The reading windows' placement was not saved.");
            Assert.True(sections.TryGetProperty("composeWindow", out _), "The compose window's placement was not saved.");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("w01");
            throw;
        }
    }

    [Fact]
    public async Task W02_exiting_closes_every_window_and_saves_the_unsaved_change_in_an_open_compose_window_first()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("w02", "結束", account, 1), _cancellationToken);
        }

        const string Subject = "結束前還沒保存的主旨";
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "結束", dovecot.Server.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [OperationJourneyTests.Subject("結束", 1)]);
            OpenInWindow(session, shell, OperationJourneyTests.Subject("結束", 1), expectedCount: 1);
            AutomationElement compose = OpenCompose(session, "someone@example.org");
            AutomationElement local = Within(compose, "MailDesk.Compose.Status.Local");
            Assert.True(Wait.UntilTrue(() => local.Name.StartsWith("已儲存", StringComparison.Ordinal), Timeout), "The new draft was not saved: " + local.Name);

            // 修改之後立刻結束：還在自動儲存的延遲之內，結束流程要先保存它
            Within(compose, "MailDesk.Compose.Subject").Patterns.Value.Pattern.SetValue(Subject);
            Assert.True(Wait.UntilTrue(() => compose.Name == Subject, Timeout), "The edit was not applied: " + compose.Name);

            // 主視窗關閉就是結束（測試的設定檔）：閱讀視窗與撰寫視窗一併關閉，程序以 0 結束
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("w02");
            throw;
        }

        Assert.Equal([Subject], EditingDraftSubjects(session.ProfileDirectory));
    }

    private static AutomationElement OpenInWindow(AppSession session, Shell shell, string subject, int expectedCount)
    {
        OperationJourneyTests.OpenRow(shell, subject);
        AutomationElement? button = Wait.Until(
            () => session.FindElement(ShellIds.ReadingPane).FindFirstDescendant(condition => condition.ByAutomationId(OpenInNewWindow)),
            Timeout);
        Assert.True(button is not null, "The reading pane header has no 'open in new window' button.");
        button!.Patterns.Invoke.Pattern.Invoke();
        Assert.True(Wait.UntilTrue(() => WindowsOf(session, ReaderWindowId).Length == expectedCount, Timeout), "The reading window did not open.");
        AutomationElement? window = Wait.Until(() => WindowsOf(session, ReaderWindowId).FirstOrDefault(candidate => candidate.Name == subject), Timeout);
        Assert.True(window is not null, $"No reading window shows '{subject}'.");
        Shell.Settle();
        return window!;
    }

    /// <summary>以第二次啟動帶 <c>mailto:</c> 網址開啟撰寫視窗：既有的執行個體開啟它。</summary>
    private static AutomationElement OpenCompose(AppSession session, string recipient)
    {
        (int exitCode, string error) = AppSession.RunToExit(["--profile", session.ProfileDirectory, "mailto:" + recipient]);
        Assert.True(exitCode == 0, "The second launch did not hand over its arguments: " + error);
        AutomationElement? window = Wait.Until(() => WindowsOf(session, ComposeWindowId).FirstOrDefault(), Timeout);
        Assert.True(window is not null, "No compose window opened.");
        Shell.Settle();
        return window!;
    }

    private static void Close(AppSession session, AutomationElement window, string automationId, int remaining)
    {
        window.Patterns.Window.Pattern.Close();
        Assert.True(Wait.UntilTrue(() => WindowsOf(session, automationId).Length == remaining, Timeout), $"The window '{automationId}' did not close.");
        Shell.Settle();
    }

    /// <summary>
    /// 第二個視窗相對於第一個往右下錯開 24（以第一個視窗所在螢幕的縮放換算成像素）；
    /// 錯開之後超出工作區時改放在工作區的左上角，這時它在第一個的左上方。
    /// </summary>
    private static void AssertOffsetOrTopLeft(AutomationElement firstWindow, Rectangle first, Rectangle second)
    {
        double step = CascadeStep * GetDpiForWindow(firstWindow.Properties.NativeWindowHandle.ValueOrDefault) / 96.0;
        bool offset = Math.Abs(second.Left - first.Left - step) <= 1 && Math.Abs(second.Top - first.Top - step) <= 1;
        bool topLeft = second.Left <= first.Left && second.Top <= first.Top;
        Assert.True(offset || topLeft, $"The second window at {second} is neither offset by {step} from {first} nor moved to the top left of the work area.");
        Assert.Equal(first.Size, second.Size);
    }

    private static void AssertSameBounds(Rectangle expected, Rectangle actual, string message) =>
        Assert.True(
            Math.Abs(expected.Left - actual.Left) <= 1 && Math.Abs(expected.Top - actual.Top) <= 1
            && Math.Abs(expected.Width - actual.Width) <= 1 && Math.Abs(expected.Height - actual.Height) <= 1,
            $"{message} Expected {expected}, actual {actual}.");

    private static AutomationElement[] WindowsOf(AppSession session, string automationId) =>
        session.MainWindow.Automation.GetDesktop().FindAllChildren(condition =>
            condition.ByProcessId(session.ProcessId).And(condition.ByAutomationId(automationId)));

    private static AutomationElement Within(AutomationElement parent, string automationId) =>
        Wait.Until(() => parent.FindFirstDescendant(condition => condition.ByAutomationId(automationId)), Timeout)
            ?? throw new InvalidOperationException($"'{automationId}' is not in the window.");

    /// <summary>程序結束之後直接讀郵件資料庫中編輯中的草稿主旨。</summary>
    private static List<string> EditingDraftSubjects(string profileDirectory)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(profileDirectory, "mail.db"),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT subject FROM draft WHERE state = 'editing' ORDER BY id";
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> subjects = [];
        while (reader.Read())
        {
            subjects.Add(reader.GetString(0));
        }

        return subjects;
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);
}
