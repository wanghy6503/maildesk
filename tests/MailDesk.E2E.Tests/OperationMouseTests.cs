using System.Drawing;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 郵件操作的滑鼠路徑，對真實的 IMAP 伺服器（Dovecot）：清單的一般點擊在放開時才選取、
/// 把沒有選取的列拖到資料夾窗格的資料夾上只搬移它而選取不變、列中的快速動作按鈕自己處理點擊而不改變選取，
/// 並以 IMAP 查詢伺服器上的結果。需要 Docker。
/// </summary>
/// <remarks>
/// 需要真正的滑鼠輸入與前景，會移動使用者的游標，所以標為明確執行（<c>--explicit only</c>）。
/// 只在開始時要求一次前景；每送出一個滑鼠事件之前都確認前景仍然是受測視窗、目標點也在受測視窗之內，
/// 不是時立刻停止並標為無法驗證。
/// </remarks>
public sealed class OperationMouseTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string Project = "專案";
    private const string Stem = "滑鼠整理";

    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact(Explicit = true)]
    public async Task The_mouse_selects_on_release_drags_one_row_to_a_folder_and_clicks_row_buttons_without_changing_the_selection()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.CreateFolderAsync(Project, _cancellationToken);
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("mouse", Stem, account, 4), _cancellationToken);
        }

        // 清單由新到舊：四、三、二、一
        string fourth = OperationJourneyTests.Subject(Stem, 4);
        string third = OperationJourneyTests.Subject(Stem, 3);
        string second = OperationJourneyTests.Subject(Stem, 2);
        string first = OperationJourneyTests.Subject(Stem, 1);

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy imap = FaultProxy.Start(dovecot.Server.Host, dovecot.Server.Port, ProxyProtocol.Imap);
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        var shell = new Shell(session);
        nint window = session.MainWindowHandle;
        try
        {
            MailAccountSetup.Add(session, account, "滑鼠", imap.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [fourth, third, second, first]);
            AutomationElement folder = WaitForFolder(session);
            OperationJourneyTests.OpenRow(shell, fourth);

            if (!KeyboardInput.TryBringToForeground(window, ForegroundTimeout))
            {
                throw new ForegroundLostException("The window under test could not be brought to the foreground; the mouse path was not run.");
            }

            // 1. 一般的點擊在放開時才選取：按住時選取不變，放開後只選取這一列並顯示它
            MouseInput.Press(window, Grip(Row(shell, second)), () =>
            {
                Thread.Sleep(400);
                Assert.Equal([fourth], Subjects(shell));
            });
            OperationJourneyTests.AssertSelectedAndShown(shell, second);

            // 2. 把沒有選取的列拖到資料夾上：游標旁說明會執行的動作；放開後只搬移它，選取與閱讀區不變
            MouseInput.Drag(window, Grip(Row(shell, third)), MouseInput.Center(folder.BoundingRectangle), TimeSpan.FromMilliseconds(400), () =>
            {
                AutomationElement hint = session.FindElement("MailDesk.FolderPane.DropHint", Timeout);
                Assert.Contains(Project, hint.Name, StringComparison.Ordinal);
                shell.Capture("mouse-drop-hint", "MailDesk.FolderPane.DropHint");
                Assert.Equal([second], Subjects(shell));
            });
            OperationJourneyTests.AssertToast(session, "已移動 1 個討論串", withUndo: true);
            Assert.True(Wait.UntilTrue(() => OperationJourneyTests.RowNamed(shell, third) is null, Timeout), "The dropped conversation stayed in the list.");
            OperationJourneyTests.AssertSelectedAndShown(shell, second);
            await WaitForServerAsync(account, Project, state => ServerMailbox.Contains(state, OperationJourneyTests.Id("mouse", 3)), "drop: in the folder");
            await WaitForServerAsync(account, "INBOX", state => !ServerMailbox.Contains(state, OperationJourneyTests.Id("mouse", 3)), "drop: out of the inbox");

            // 3. 滑過一列顯示它的快速動作；按下封存只處理這一列，選取與閱讀區不變
            AutomationElement row = Row(shell, first);
            MouseInput.MoveTo(window, Grip(row));
            AutomationElement? archive = null;
            Assert.True(
                Wait.UntilTrue(() => (archive = row.FindFirstDescendant(condition => condition.ByAutomationId("mail.archive"))) is { } button && !button.Properties.IsOffscreen.ValueOrDefault, Timeout),
                "The hovered row did not show its quick actions.");
            shell.Capture("mouse-row-hover");
            MouseInput.Click(window, MouseInput.Center(archive!.BoundingRectangle));
            OperationJourneyTests.AssertToast(session, "已封存 1 個討論串", withUndo: true);
            Assert.True(Wait.UntilTrue(() => OperationJourneyTests.RowNamed(shell, first) is null, Timeout), "The archived conversation stayed in the list.");
            OperationJourneyTests.AssertSelectedAndShown(shell, second);
            await WaitForServerAsync(account, "Archive", state => ServerMailbox.Contains(state, OperationJourneyTests.Id("mouse", 1)), "quick action: in the archive");
            await WaitForServerAsync(account, "INBOX", state => !ServerMailbox.Contains(state, OperationJourneyTests.Id("mouse", 1)), "quick action: out of the inbox");

            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("operation-mouse");
            throw;
        }

        string[] commands = [.. imap.Transcript.ClientCommands()];
        Assert.Contains(commands, command => command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(commands, command => command.Trim().Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase));
    }

    private static AutomationElement Row(Shell shell, string subject) =>
        OperationJourneyTests.RowNamed(shell, subject) ?? throw new InvalidOperationException($"'{subject}' is not in the list.");

    /// <summary>列的左側四分之一處：寄件者與主旨所在，離右側的快速動作與左側的勾選方塊都夠遠。</summary>
    private static Point Grip(AutomationElement row)
    {
        Rectangle bounds = row.BoundingRectangle;
        return new Point(bounds.Left + (bounds.Width / 4), bounds.Top + (bounds.Height / 2));
    }

    /// <summary>選取的列的主旨，依清單順序。</summary>
    private static string[] Subjects(Shell shell)
    {
        string[] selected = OperationJourneyTests.SelectedNames(shell);
        return [.. Enumerable.Range(1, 4).Reverse()
            .Select(index => OperationJourneyTests.Subject(Stem, index))
            .Where(subject => selected.Any(name => name.Contains(subject, StringComparison.Ordinal)))];
    }

    private static AutomationElement WaitForFolder(AppSession session)
    {
        AutomationElement folders = session.FindElement(ShellIds.FolderPane);
        return Wait.Until(
            () => folders.FindAllDescendants(condition => condition.ByClassName("NavItem")).FirstOrDefault(item => item.Name == Project),
            Timeout) ?? throw new InvalidOperationException("The folder did not appear in the folder pane.");
    }

    private async Task WaitForServerAsync(ImapTestAccount account, string folder, Func<FolderState, bool> condition, string step)
    {
        (FolderState state, bool satisfied) = await ServerMailbox.WaitForAsync(account, folder, condition, Timeout, _cancellationToken);
        Assert.True(satisfied, $"The server did not reach the expected state ({step}) in {folder}: {ServerMailbox.Describe(state)}");
    }
}
