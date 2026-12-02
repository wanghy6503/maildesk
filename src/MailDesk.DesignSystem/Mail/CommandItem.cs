using System.ComponentModel;
using System.Windows.Input;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 元件中由呼叫端提供的一個動作：郵件列的快速動作、批次命令、空狀態與行內通知的動作、附件的動作。
/// </summary>
/// <remarks>
/// 內容在建立後不變；可用性或文字改變時由呼叫端換成新的項目。
/// 不可用的動作仍然顯示、可用鍵盤到達並能取得原因，啟動時由命令本身回應。
/// </remarks>
public sealed class CommandItem : INotifyPropertyChanged
{
    // 內容不會改變，所以從不發出通知。實作這個介面是為了讓繫結直接得知「不會變」，
    // 而不是改以反射監聽屬性（那會讓繫結的目標在整個程序期間無法回收）
    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add { }
        remove { }
    }

    /// <summary>穩定的自動化識別碼，通常是命令的識別字。</summary>
    public required string Id { get; init; }

    public required string Label { get; init; }

    /// <summary>Fluent System Icons 的符號名稱（例如 <c>Archive20</c>）；沒有圖示時為 <see langword="null"/>。</summary>
    public string? Icon { get; init; }

    public ICommand? Command { get; init; }

    /// <summary>不可用的原因；空白表示可用。</summary>
    public string? UnavailableReason { get; init; }

    /// <summary>補充說明，例如批次命令「會處理 3 個、略過 2 個」。</summary>
    public string? Detail { get; init; }
}
