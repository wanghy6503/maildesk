using System.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Tray;

/// <summary>所有帳號收件匣的未讀郵件數，供系統匣的提示文字與工作列的徽章使用。</summary>
public interface IInboxUnreadCount
{
    /// <summary>目前的未讀數。</summary>
    int Unread { get; }

    /// <summary>未讀數改變之後引發。</summary>
    event EventHandler? Changed;
}

/// <summary>
/// <see cref="IInboxUnreadCount"/> 的實作：直接取資料夾窗格中統一收件匣的未讀數，系統匣與工作列顯示的數字
/// 因此永遠與使用者在資料夾窗格看到的相同，不另外查詢郵件資料庫。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class FolderTreeInboxUnreadCount : IInboxUnreadCount, IDisposable
{
    private readonly CrossAccountItemViewModel _unifiedInbox;

    /// <param name="folders">資料夾窗格；其中的統一收件匣項目是計數的來源。</param>
    /// <exception cref="ArgumentException"><paramref name="folders"/> 沒有統一收件匣的項目。</exception>
    public FolderTreeInboxUnreadCount(FolderTreeViewModel folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        _unifiedInbox = folders.CrossAccountItems.FirstOrDefault(item => item.Kind == MailboxViewKind.UnifiedInbox)
            ?? throw new ArgumentException("The folder pane has no unified inbox item.", nameof(folders));
        _unifiedInbox.PropertyChanged += OnUnifiedInboxChanged;
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public int Unread => _unifiedInbox.UnreadCount;

    public void Dispose() => _unifiedInbox.PropertyChanged -= OnUnifiedInboxChanged;

    private void OnUnifiedInboxChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CrossAccountItemViewModel.UnreadCount) or null or "")
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
