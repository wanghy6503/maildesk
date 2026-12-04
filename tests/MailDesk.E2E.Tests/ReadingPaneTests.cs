using System.Drawing;
using System.Globalization;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 閱讀窗格接上真實的郵件資料庫：開啟討論串、內嵌圖片顯示、遠端內容阻擋與放行（重新啟動後仍是放行），
/// 以及把附件另存到磁碟。
/// </summary>
/// <remarks>
/// 測試只使用 UI Automation 的樣式（叫用、設定數值），不送出作業系統層級的鍵盤或滑鼠輸入，
/// 也不把視窗帶到前景；截圖只擷取受測視窗自己的畫面。附件只「另存」，不以「開啟」啟動任何系統程式。
/// </remarks>
public sealed class ReadingPaneTests
{
    /// <summary>遠端內容的通知在阻擋與放行兩種狀態下的文字。</summary>
    private const string Blocked = "已阻擋遠端內容";

    private const string Shown = "已顯示這封郵件的遠端內容";

    private static string AllowSender => $"一律顯示來自 {ReadingMailbox.SenderAddress} 的遠端內容";

    [Fact]
    public void A_thread_shows_its_inline_picture_blocks_remote_content_and_remembers_an_allowed_sender()
    {
        // 測試環境結束工作階段時會刪掉它的設定檔目錄，所以先留一份：重新啟動要讀到同樣的設定與郵件
        string kept = Path.Combine(Path.GetTempPath(), "MailDesk.E2E", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(kept);
        using (AppSession session = Launch(AppTheme.Light))
        {
            var shell = new Shell(session);
            try
            {
                OpenThread(shell);

                // 內嵌圖片以 cid: 對應到已下載的部分並寫進框架；遠端圖片維持佔位
                AutomationElement page = session.FindElement(ShellIds.ReadingPage);
                Assert.NotNull(Find(page, "首頁視覺"));
                Assert.NotNull(Find(page, "形象照"));

                // 已阻擋的通知帶兩個放行動作，而且說明移除了幾個追蹤像素
                Assert.NotNull(Find(page, Blocked));
                Assert.NotNull(Find(page, "已移除 1 個追蹤像素"));
                Assert.NotNull(Find(page, "顯示這封郵件的遠端內容"));

                string light = shell.Capture("reading-light", ShellIds.ReadingPane);
                TestContext.Current.TestOutputHelper?.WriteLine("light theme: " + light);
                AssertPictureIsOnScreen(light);

                // 放行這個寄件者：通知改變，位址寫進設定檔
                Invoke(page, AllowSender);
                Assert.True(
                    Wait.UntilTrue(() => Find(page, Shown) is not null, TimeSpan.FromSeconds(10)),
                    "The remote content notice did not change after the sender was allowed.");
                Assert.Null(Find(page, Blocked));

                Assert.Contains(
                    ReadingMailbox.SenderAddress,
                    ReadingMailbox.AllowedSenderInSettings(session.ProfileDirectory),
                    StringComparison.Ordinal);

                Assert.Equal(0, session.Close());
                ReadingMailbox.CopyProfile(session.ProfileDirectory, kept);
            }
            catch
            {
                session.TryCaptureDiagnosticScreenshot("reading-pane");
                throw;
            }
        }

        // 重新啟動（同一個設定檔目錄的內容）：寄件者仍然是放行的
        var options = new AppLaunchOptions
        {
            Theme = AppTheme.Dark,
            PrepareProfile = directory => ReadingMailbox.CopyProfile(kept, directory),
        };
        using AppSession restarted = AppSession.Launch(options);
        var restartedShell = new Shell(restarted);
        try
        {
            OpenThread(restartedShell);
            AutomationElement page = restarted.FindElement(ShellIds.ReadingPage);

            Assert.True(
                Wait.UntilTrue(() => Find(page, Shown) is not null, TimeSpan.FromSeconds(15)),
                "The sender's allowance did not survive a restart.");
            Assert.Null(Find(page, Blocked));
            Assert.Null(Find(page, AllowSender));

            string dark = restartedShell.Capture("reading-dark", ShellIds.ReadingPane);
            TestContext.Current.TestOutputHelper?.WriteLine("dark theme: " + dark);
            AssertPictureIsOnScreen(dark);

            Assert.Equal(0, restarted.Close());
        }
        catch
        {
            restarted.TryCaptureDiagnosticScreenshot("reading-pane-restarted");
            throw;
        }
        finally
        {
            try
            {
                Directory.Delete(kept, recursive: true);
            }
            catch (IOException)
            {
                // 暫存的設定檔副本留著不影響測試結果
            }
        }
    }

    [Fact]
    public void Saving_an_attachment_writes_its_content_and_marks_it_as_coming_from_the_internet()
    {
        string destination = Path.Combine(Path.GetTempPath(), "MailDesk.E2E", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(destination);
        string file = Path.Combine(destination, ReadingMailbox.AttachmentName);

        using AppSession session = Launch(AppTheme.Light);
        var shell = new Shell(session);
        try
        {
            OpenThread(shell);
            AutomationElement page = session.FindElement(ShellIds.ReadingPage);

            // 附件列顯示檔名、大小與狀態；頁面把主檔名與副檔名分成兩段，名稱因此以包含比對
            Assert.NotNull(FindContaining(page, "報價單"));
            Assert.NotNull(Find(page, "已下載"));

            Invoke(page, "另存新檔");
            SaveInFileDialog(session, file);

            Assert.True(
                Wait.UntilTrue(() => File.Exists(file) && new FileInfo(file).Length > 0, TimeSpan.FromSeconds(20)),
                "The attachment was not written to the chosen file.");
            Assert.Equal(ReadingMailbox.AttachmentContent, File.ReadAllBytes(file));

            // 寫到磁碟的附件帶網際網路區域的來源標記
            string zone = file + ":Zone.Identifier";
            Assert.True(File.Exists(zone), "The saved attachment has no Zone.Identifier stream.");
            Assert.Contains("ZoneId=3", File.ReadAllText(zone), StringComparison.Ordinal);

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("reading-attachment");
            throw;
        }
        finally
        {
            try
            {
                Directory.Delete(destination, recursive: true);
            }
            catch (IOException)
            {
                // 暫存資料夾留著不影響測試結果
            }
        }
    }

    private static AppSession Launch(AppTheme theme) => AppSession.Launch(new AppLaunchOptions
    {
        Theme = theme,
        PrepareProfile = directory =>
        {
            ProfileSettings.InChinese().Window(20, 20, 1440, 900).WriteTo(directory);
            ReadingMailbox.Create(directory);
        },
    });

    /// <summary>選取唯一的討論串，並等到閱讀頁顯示那封 HTML 郵件。</summary>
    private static void OpenThread(Shell shell)
    {
        shell.SelectRow(0);
        AutomationElement subject = shell.WaitForThread();
        Assert.Equal(ReadingMailbox.Subject, subject.Name);

        AutomationElement page = shell.Session.FindElement(ShellIds.ReadingPage);
        Assert.True(
            Wait.UntilTrue(() => Find(page, "附上首頁的視覺方向，完整說明在附件中。") is not null, TimeSpan.FromSeconds(20)),
            "The reading page did not show the HTML message.");
        Shell.Settle();
    }

    private static AutomationElement? Find(AutomationElement page, string name) =>
        page.FindFirstDescendant(condition => condition.ByName(name));

    private static AutomationElement? FindContaining(AutomationElement page, string text) =>
        page.FindAllDescendants()
            .FirstOrDefault(element => (element.Properties.Name.ValueOrDefault ?? string.Empty).Contains(text, StringComparison.Ordinal));

    private static void Invoke(AutomationElement page, string name)
    {
        AutomationElement? button = Wait.Until(() => Find(page, name), TimeSpan.FromSeconds(10));
        Assert.True(button is not null, $"The reading page has no '{name}'.");
        button!.Patterns.Invoke.Pattern.Invoke();
    }

    /// <summary>
    /// 以 UI Automation 操作系統的「另存新檔」對話框：填入完整路徑再叫用「存檔」。
    /// 不送出鍵盤或滑鼠輸入，因此不需要把對話框帶到前景。
    /// </summary>
    private static void SaveInFileDialog(AppSession session, string path)
    {
        AutomationElement? dialog = Wait.Until(
            () => session.MainWindow.ModalWindows.FirstOrDefault(window => window.Properties.ClassName.ValueOrDefault == "#32770"),
            TimeSpan.FromSeconds(20));
        Assert.True(dialog is not null, "The save dialog did not appear.");

        // 通用對話框的檔名欄位識別碼是 1001；它是組合方塊時，要設定值的是其中的編輯欄位
        AutomationElement? name = Wait.Until(
            () => dialog!.FindFirstDescendant(condition => condition.ByAutomationId("1001")) is { } field
                ? (field.Patterns.Value.IsSupported ? field : field.FindFirstDescendant(condition => condition.ByControlType(ControlType.Edit)))
                : null,
            TimeSpan.FromSeconds(10));
        Assert.True(name is not null, "The save dialog has no file name field.");
        name!.Patterns.Value.Pattern.SetValue(path);

        AutomationElement? save = Wait.Until(
            () => dialog!.FindAllDescendants(condition => condition.ByControlType(ControlType.Button))
                .FirstOrDefault(button => (button.Properties.Name.ValueOrDefault ?? string.Empty) is "儲存(S)" or "存檔(S)" or "儲存" or "存檔" or "Save"),
            TimeSpan.FromSeconds(10));
        Assert.True(save is not null, "The save dialog has no save button.");
        save!.Patterns.Invoke.Pattern.Invoke();
    }

    /// <summary>
    /// 受測視窗自己的截圖中，內嵌圖片的顏色占了可觀的面積：圖片確實被解碼並畫出來，不是佔位。
    /// </summary>
    internal static void AssertPictureIsOnScreen(string screenshot)
    {
        (byte red, byte green, byte blue) = ReadingMailbox.PictureColor;
        using var bitmap = new Bitmap(screenshot);
        int matching = 0;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                Color pixel = bitmap.GetPixel(x, y);
                if (Math.Abs(pixel.R - red) <= 12 && Math.Abs(pixel.G - green) <= 12 && Math.Abs(pixel.B - blue) <= 12)
                {
                    matching++;
                }
            }
        }

        // 圖片是 320×180 的 CSS 像素；顯示器的縮放只會讓它更大，而閱讀窗格中沒有其他東西是這個顏色
        int expected = ReadingMailbox.PictureWidth * ReadingMailbox.PictureHeight / 2;
        Assert.True(
            matching >= expected,
            string.Create(CultureInfo.InvariantCulture, $"Only {matching} pixels of the inline picture's colour are in {screenshot}; at least {expected} were expected."));
    }
}
