using System.Diagnostics;
using System.IO;
using System.Windows;

namespace MailDesk.UiProbe;

/// <summary>
/// 介面技術堆疊的驗證工具。不帶參數時開啟視窗供人工操作；
/// 帶 <c>--verify 目錄</c> 時自動走完所有檢查並輸出截圖與報告；
/// 帶 <c>--measure-startup 檔案</c> 時只量測啟動時間後立即結束。
/// <c>--web-control hwnd|composition</c> 選擇要驗證的網頁控制項，
/// <c>--no-input</c> 讓視窗不取得焦點並略過需要模擬輸入的檢查。
/// </summary>
public partial class App : Application
{
    /// <summary>作業系統記錄的程序建立時間，作為所有啟動時間量測的起點。</summary>
    public static DateTime ProcessStartUtc { get; } = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    public static double MillisecondsSinceProcessStart => (DateTime.UtcNow - ProcessStartUtc).TotalMilliseconds;

    public static ProbeOptions Options { get; private set; } = new(null, null, WebControlKind.Hwnd, true);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ProbeOptions options = ProbeOptions.Parse(e.Args);
        Options = options;
        MainWindow window = new(options) { ShowActivated = options.SimulateInput };
        MainWindow = window;
        window.Show();
    }
}

/// <summary>承載網頁內容的兩種方式：畫在 WPF 視覺樹內，或是獨立的子視窗。</summary>
public enum WebControlKind
{
    Composition,
    Hwnd,
}

/// <param name="VerifyOutputDirectory">自動驗證的輸出目錄；未指定時不執行自動驗證。</param>
/// <param name="StartupReportFile">只量測啟動時間時的輸出檔。</param>
/// <param name="WebControl">要驗證的網頁控制項。</param>
/// <param name="SimulateInput">
/// 是否模擬鍵盤與滑鼠。模擬輸入必須把視窗帶到前景，會打斷正在使用這台電腦的人；
/// 關閉時視窗不取得焦點，只執行不需要輸入的檢查。
/// </param>
public sealed record ProbeOptions(string? VerifyOutputDirectory, string? StartupReportFile, WebControlKind WebControl, bool SimulateInput)
{
    public static ProbeOptions Parse(string[] args)
    {
        string? verify = null;
        string? startup = null;
        WebControlKind webControl = WebControlKind.Hwnd;
        bool simulateInput = !args.Contains("--no-input");
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] == "--verify")
            {
                verify = Path.GetFullPath(args[++i]);
            }
            else if (args[i] == "--measure-startup")
            {
                startup = Path.GetFullPath(args[++i]);
            }
            else if (args[i] == "--web-control")
            {
                webControl = Enum.Parse<WebControlKind>(args[++i], ignoreCase: true);
            }
        }

        return new ProbeOptions(verify, startup, webControl, simulateInput);
    }
}
