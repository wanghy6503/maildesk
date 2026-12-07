using System.Windows;

namespace MailDesk.Desktop.LocalArchive;

/// <summary>主視窗之外另開的視窗共用的收尾。</summary>
internal static class AuxiliaryWindow
{
    /// <summary>
    /// 主視窗關閉時一併關閉這個視窗：否則程式會只剩它而繼續執行。
    /// 不設定 <see cref="Window.Owner"/>，這個視窗才能獨立排列、而且主視窗最小化時不跟著消失。
    /// </summary>
    public static void CloseWithMainWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (Application.Current?.MainWindow is not { } main || ReferenceEquals(main, window))
        {
            return;
        }

        void CloseThis(object? sender, EventArgs e) => window.Close();
        main.Closed += CloseThis;
        window.Closed += (_, _) => main.Closed -= CloseThis;
    }
}
