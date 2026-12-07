using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MailDesk.Desktop.Shell;

/// <summary>
/// 讓疊在標題列上的控制項（搜尋欄、需要處理的數量）可以用滑鼠點選。
/// </summary>
/// <remarks>
/// WPF-UI 的標題列在視窗程序的層級回答標題列範圍內的點擊測試，疊在它上面的控制項一律被當成可拖曳的標題列；
/// 它在 WPF 的訊息攔截之前就回答，所以 <c>WindowChrome.IsHitTestVisibleInChrome</c> 與 WPF 的訊息攔截都沒有作用。
/// 這裡在第一次繪製之後（標題列已經接上視窗程序）再加上一層視窗子類別，後加上的子類別先收到訊息：
/// 滑鼠在指定的控制項範圍內時回答「一般區域」，其他位置照常交給標題列。
/// 子類別程序的委派由這個物件持有，呼叫端要在視窗存在期間持有這個物件。
/// </remarks>
internal sealed partial class TitleBarClickableArea
{
    private const uint WmNcHitTest = 0x0084;
    private const uint WmNcDestroy = 0x0082;
    private const nint HtClient = 1;
    private const nuint SubclassId = 1;

    private readonly Window _window;
    private readonly FrameworkElement[] _elements;
    private readonly SubclassProcedure _procedure;

    public TitleBarClickableArea(Window window, params FrameworkElement[] elements)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
        _elements = elements;
        _procedure = Procedure;
        window.ContentRendered += OnContentRendered;
    }

    private delegate nint SubclassProcedure(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);

    private void OnContentRendered(object? sender, EventArgs e)
    {
        _window.ContentRendered -= OnContentRendered;
        SetWindowSubclass(new WindowInteropHelper(_window).Handle, _procedure, SubclassId, 0);
    }

    private nint Procedure(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == WmNcHitTest && Covers(lParam))
        {
            return HtClient;
        }

        if (message == WmNcDestroy)
        {
            RemoveWindowSubclass(window, _procedure, SubclassId);
        }

        return DefSubclassProc(window, message, wParam, lParam);
    }

    private bool Covers(nint lParam)
    {
        // 座標是螢幕的實體像素，以兩個有號的 16 位元值放在 lParam 中（多螢幕時可能是負值）
        long packed = lParam;
        var screen = new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF));
        return _elements.Any(element => Contains(element, screen));
    }

    private static bool Contains(FrameworkElement element, Point screen)
    {
        if (!element.IsVisible || PresentationSource.FromVisual(element) is null)
        {
            return false;
        }

        Point local = element.PointFromScreen(screen);
        return local.X >= 0 && local.Y >= 0 && local.X < element.ActualWidth && local.Y < element.ActualHeight;
    }

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(nint window, SubclassProcedure procedure, nuint id, nuint data);

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveWindowSubclass(nint window, SubclassProcedure procedure, nuint id);

    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
}
