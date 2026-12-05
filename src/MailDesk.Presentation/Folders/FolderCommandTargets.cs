using System.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Folders;

/// <summary>
/// 資料夾與標籤管理的命令作用在資料夾窗格的哪一個項目：最近的內容區域是導覽時，是導覽中鍵盤焦點所在
/// 或按右鍵的項目；外殼還沒回報任何項目時，是目前檢視在資料夾窗格中的項目。
/// </summary>
/// <remarks>
/// 帳號節點不是檢視，只能經由焦點或右鍵成為作用對象。命令的作用對象（<see cref="CommandTargetKind.Folder"/>）的項目型別是
/// <see cref="FolderTarget"/>。只能在介面執行緒上使用。
/// </remarks>
public sealed class FolderCommandTargets : IDisposable
{
    private readonly WorkspaceContext _workspace;
    private FolderTarget? _focused;

    public FolderCommandTargets(WorkspaceContext workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        _workspace = workspace;
        _workspace.ViewChanged += OnViewChanged;
        _workspace.Focus.PropertyChanged += OnFocusChanged;
    }

    /// <summary>作用對象可能已經改變；依它決定的可用性要重新取得。</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// 外殼回報的項目：導覽中的項目取得鍵盤焦點或被按右鍵時設定。切換檢視時清除，之後回到目前檢視的項目，
    /// 直到外殼再回報。
    /// </summary>
    public FolderTarget? Focused
    {
        get => _focused;
        set
        {
            if (_focused != value)
            {
                _focused = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>命令的作用對象；最近的內容區域不是導覽時為 <see langword="null"/>。</summary>
    public FolderTarget? Current =>
        _workspace.Focus.LastContentRegion == FocusRegion.Navigation ? Focused ?? Of(_workspace.CurrentView) : null;

    /// <summary>命令系統的作用對象：<see cref="Current"/> 包成「資料夾」種類；沒有時為 <see langword="null"/>。</summary>
    public CommandTarget? CommandTarget => Current is { } target ? new CommandTarget(CommandTargetKind.Folder, [target]) : null;

    /// <summary>命令的作用對象中的項目；作用對象不是資料夾窗格的項目時擲出例外。</summary>
    /// <exception cref="ArgumentException">作用對象的項目不是 <see cref="FolderTarget"/>。</exception>
    public static FolderTarget TargetOf(CommandTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Items is [FolderTarget folder]
            ? folder
            : throw new ArgumentException("A folder command acts on one folder pane item.", nameof(target));
    }

    /// <summary>資料夾窗格中與這個檢視對應的項目（搜尋與篩選不改變位置）。</summary>
    public static FolderTarget Of(MailboxView view) => FolderTarget.Of(view);

    /// <summary>
    /// 資料夾窗格中一個節點對應的項目：跨帳號檢視、資料夾或標籤、帳號節點；其他物件為 <see langword="null"/>。
    /// </summary>
    public static FolderTarget? Of(object? node) => node switch
    {
        CrossAccountItemViewModel item => FolderTarget.ForCrossAccountView(item.Kind),
        FolderNodeViewModel folder => FolderTarget.ForCollection(folder.View.Account!.Value, folder.Id),
        AccountNodeViewModel account => FolderTarget.ForAccount(account.Id),
        _ => null,
    };

    public void Dispose()
    {
        _workspace.ViewChanged -= OnViewChanged;
        _workspace.Focus.PropertyChanged -= OnFocusChanged;
    }

    // 焦點進出導覽時作用對象出現或消失
    private void OnFocusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FocusRegions.LastContentRegion))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnViewChanged(object? sender, EventArgs e)
    {
        _focused = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
