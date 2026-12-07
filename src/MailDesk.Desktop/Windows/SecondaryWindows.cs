using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Core.Settings;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Tray;
using MailDesk.Presentation.Windows;

namespace MailDesk.Desktop.Windows;

/// <summary>
/// 主視窗以外的非強制回應視窗共用的收尾：依類型記憶位置（還原、錯開與可見範圍的檢查）、關閉時焦點返回，
/// 以及主視窗真的關閉（結束 MailDesk）時一併關閉。整個應用程式一個。
/// </summary>
/// <remarks>
/// 只能在介面執行緒上使用。對話框性質的小視窗（以 <see cref="Window.ShowDialog"/> 顯示）不要接上：它們以擁有者置中，不記憶位置。
/// 位置的套用依賴每螢幕 DPI 感知的視窗行為：在視窗的控制代碼建立之後、顯示之前，以視窗目前所在螢幕的比例把實體像素換算成視窗的座標；
/// 視窗之後移到縮放不同的螢幕時，由視窗自己依新的 DPI 調整實體大小，大小在與縮放無關的單位下不變。
/// </remarks>
public sealed class SecondaryWindows
{
    private readonly WindowPlacementMemory _memory;
    private readonly IApplicationShutdown? _shutdown;

    /// <param name="settings">保存各類視窗位置的設定。</param>
    /// <param name="shutdown">共同的結束流程；結束中不搬動焦點。沒有時一律視為不在結束中。</param>
    public SecondaryWindows(ISettingsStore settings, IApplicationShutdown? shutdown = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _memory = new WindowPlacementMemory(settings);
        _shutdown = shutdown;
    }

    /// <summary>目前開著的 <paramref name="kind"/> 類視窗數量。</summary>
    public int OpenCount(string kind) => _memory.OpenWindows(kind).Count;

    /// <summary>
    /// 接上一個剛建立、還沒有顯示的視窗：在 <see cref="Window.Show"/> 之前、呼叫端設定好預設的
    /// <see cref="Window.WindowStartupLocation"/> 之後呼叫一次。
    /// <list type="bullet">
    /// <item>這類視窗已經開著時，新視窗相對於最後開啟的那一個錯開；否則以這類視窗最後關閉的位置還原（調整到目前的螢幕抓得到）。
    /// 還沒有保存過時維持呼叫端預設的位置。</item>
    /// <item>關閉時保存它的位置為這類視窗的位置。</item>
    /// <item>關閉時若它是作用中的視窗：開啟它的視窗還開著而且看得到時啟用那個視窗，否則主視窗看得到時啟用主視窗；隱藏在系統匣的主視窗不會被叫出來。</item>
    /// <item>主視窗真的關閉時一併關閉它。</item>
    /// </list>
    /// </summary>
    /// <param name="window">要接上的視窗。</param>
    /// <param name="kind">視窗類型（<see cref="WindowKinds"/>），決定共用哪一組位置。</param>
    /// <param name="opener">開啟它的視窗；省略時是目前作用中的視窗，沒有時是主視窗。</param>
    /// <example><code>secondaryWindows.Attach(window, WindowKinds.Settings);</code></example>
    public void Attach(Window window, string kind, Window? opener = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        Window? main = Application.Current?.MainWindow;
        if (ReferenceEquals(main, window))
        {
            throw new ArgumentException("The main window keeps its own placement.", nameof(window));
        }

        opener ??= ActiveWindow(window) ?? main;
        var placed = new PlacedWindow(window);
        DisplayLayout layout = ScreenWorkAreas.Layout();
        WindowTarget? target = _memory.Opening(placed, kind, layout, FallbackScreen(layout, main), Limits(window));
        if (target is not null)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            if (PresentationSource.FromVisual(window) is not null)
            {
                Apply(window, target);
            }
            else
            {
                void OnSourceInitialized(object? sender, EventArgs e)
                {
                    window.SourceInitialized -= OnSourceInitialized;
                    Apply(window, target);
                }

                window.SourceInitialized += OnSourceInitialized;
            }
        }

        // 關閉可能被取消（例如撰寫視窗先保存）：每次要關閉時都記下當時的樣子，真的關閉時才保存
        WindowSnapshot? lastSeen = null;
        bool wasActive = false;
        window.Closing += (_, _) =>
        {
            lastSeen = placed.Snapshot ?? lastSeen;
            wasActive = window.IsActive;
        };

        void CloseWithMainWindow(object? sender, EventArgs e) => window.Close();
        if (main is not null)
        {
            main.Closed += CloseWithMainWindow;
        }

        window.Closed += (_, _) =>
        {
            if (main is not null)
            {
                main.Closed -= CloseWithMainWindow;
            }

            _memory.Closed(placed, lastSeen, ScreenWorkAreas.Layout());
            if (_shutdown?.IsExiting != true)
            {
                // 關閉之後系統才把作用中的視窗交給下一個視窗：等這一輪的啟用處理完再啟用，才不會被它蓋掉
                window.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => ReturnFocus(wasActive, opener, main));
            }
        };
    }

    private void ReturnFocus(bool wasActive, Window? opener, Window? main)
    {
        if (_shutdown?.IsExiting == true)
        {
            return;
        }

        switch (FocusReturn.Choose(wasActive, IsShown(opener), IsShown(main)))
        {
            case FocusReturnTarget.Opener:
                opener!.Activate();
                break;
            case FocusReturnTarget.MainWindow:
                main!.Activate();
                break;
        }
    }

    /// <summary>還沒有關閉、顯示中（沒有隱藏到系統匣）而且沒有最小化。</summary>
    private static bool IsShown(Window? window) =>
        window is not null
        && PresentationSource.FromVisual(window) is not null
        && window.IsVisible
        && window.WindowState != WindowState.Minimized;

    private static Window? ActiveWindow(Window except) =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive && !ReferenceEquals(window, except));

    /// <summary>位置抓不到時置中的螢幕：主視窗所在的螢幕；主視窗隱藏時為主要螢幕。</summary>
    private static DisplayScreen FallbackScreen(DisplayLayout layout, Window? main) =>
        main is { IsVisible: true } && PlacedWindow.Capture(main) is { } snapshot
            ? layout.ScreenOf(snapshot.Bounds) ?? layout.Primary
            : layout.Primary;

    private static WindowSizeLimits Limits(Window window) => new(
        double.IsFinite(window.MinWidth) ? window.MinWidth : 0,
        double.IsFinite(window.MinHeight) ? window.MinHeight : 0,
        LayoutTokens.Get("Md.Layout.TitleBarHeight"));

    /// <summary>位置是實體像素，以視窗目前所在螢幕的比例換算成視窗的座標；大小本來就是與縮放無關的單位。</summary>
    private static void Apply(Window window, WindowTarget target)
    {
        double scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        window.Left = target.Left / scale;
        window.Top = target.Top / scale;
        window.Width = target.Width;
        window.Height = target.Height;
        window.WindowState = target.IsMaximized ? WindowState.Maximized : WindowState.Normal;
    }

    private sealed class PlacedWindow(Window window) : IPlacedWindow
    {
        public WindowSnapshot? Snapshot => Capture(window);

        /// <summary>視窗目前的樣子；還沒有建立或已經關閉時為 <see langword="null"/>。最大化或最小化時取還原後的範圍。</summary>
        public static WindowSnapshot? Capture(Window window)
        {
            if (PresentationSource.FromVisual(window) is null)
            {
                return null;
            }

            Rect bounds = window.WindowState == WindowState.Normal
                ? new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight)
                : window.RestoreBounds;
            if (bounds.IsEmpty || !(bounds.Width > 0) || !(bounds.Height > 0) || !double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Top))
            {
                return null;
            }

            double scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            return new WindowSnapshot(
                new PixelRect(bounds.Left * scale, bounds.Top * scale, bounds.Width * scale, bounds.Height * scale),
                scale,
                window.WindowState == WindowState.Maximized);
        }
    }
}
