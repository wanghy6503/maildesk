using System.ComponentModel;
using MailDesk.DesignSystem.Controls;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Rules;

namespace MailDesk.Desktop.Rules;

/// <summary>
/// 規則的管理視窗。確認對話框顯示在這個視窗上；清單以拖曳或 Alt+方向鍵要求的移動交給呈現模型寫入。
/// 關閉前重跑進行中時確認停止、有未儲存的變更時詢問。
/// </summary>
internal sealed partial class RulesWindow : IConfirmationPresenter
{
    private readonly RulesViewModel _rules;
    private readonly Action<Task> _watch;
    private bool _closeAllowed;
    private bool _closing;

    /// <param name="rules">管理介面的呈現模型；視窗關閉時釋放。</param>
    /// <param name="watch">觀察背景工作（失敗只記錄）。</param>
    public RulesWindow(RulesViewModel rules, Action<Task> watch)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(watch);
        _rules = rules;
        _watch = watch;
        InitializeComponent();
        DataContext = rules;
        rules.Confirmations = new ConfirmationService(this);
    }

    public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog) => DialogConfirmations.ShowAsync(Dialogs, dialog);

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeAllowed)
        {
            return;
        }

        // 確認是非同步的：先取消這次關閉，確認可以關閉之後再關閉
        e.Cancel = true;
        if (!_closing)
        {
            _closing = true;
            _watch(ConfirmAndCloseAsync());
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _rules.Dispose();
    }

    private async Task ConfirmAndCloseAsync()
    {
        try
        {
            // 沒有需要確認的事時確認會同步完成；先讓這次的關閉事件結束，關閉事件中再呼叫 Close 會被忽略，視窗就關不掉
            await Task.Yield();
            if (await _rules.ConfirmCloseAsync())
            {
                _closeAllowed = true;
                Close();
            }
        }
        finally
        {
            _closing = false;
        }
    }

    private void OnMoveRequested(object? sender, ListMoveRequestedEventArgs e) => _watch(_rules.MoveAsync(e.From, e.To));
}
