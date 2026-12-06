using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Desktop.Ai;

/// <summary>
/// AI 管理視窗。每個分頁的內容以登錄的檢視顯示（依分頁 ViewModel 的型別套用）；確認對話框顯示在這個視窗上。
/// 關閉前有未儲存的變更時逐頁詢問。
/// </summary>
internal sealed partial class AiSettingsWindow : IConfirmationPresenter
{
    private readonly AiSettingsViewModel _settings;
    private readonly Action<Task> _watch;
    private bool _closeAllowed;
    private bool _closing;

    /// <param name="settings">管理視窗的呈現模型；視窗關閉時釋放。</param>
    /// <param name="views">分頁 ViewModel 的型別與它的檢視型別。</param>
    /// <param name="watch">觀察背景工作（失敗只記錄）。</param>
    public AiSettingsWindow(AiSettingsViewModel settings, IEnumerable<(Type Page, Type View)> views, Action<Task> watch)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(watch);
        _settings = settings;
        _watch = watch;
        InitializeComponent();

        // 分頁的檢視由各自的模組登錄：依 ViewModel 的型別加入隱含的資料範本，索引標籤的內容因此套用對應的檢視
        foreach ((Type page, Type view) in views)
        {
            Resources.Add(new DataTemplateKey(page), new DataTemplate(page) { VisualTree = new FrameworkElementFactory(view) });
        }

        // 索引標籤保留控制項庫的樣式，自動化識別碼與名稱在產生之後才設定（不以容器樣式取代原本的樣式）
        Pages.ItemContainerGenerator.StatusChanged += (_, _) => NameTabs();

        DataContext = settings;
        settings.Confirmations = new ConfirmationService(this);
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
        _settings.Dispose();
    }

    private void NameTabs()
    {
        if (Pages.ItemContainerGenerator.Status != GeneratorStatus.ContainersGenerated)
        {
            return;
        }

        foreach (IAiSettingsPage page in _settings.Pages)
        {
            if (Pages.ItemContainerGenerator.ContainerFromItem(page) is TabItem tab)
            {
                AutomationProperties.SetAutomationId(tab, "MailDesk.AiSettings.Page." + page.Id);
                AutomationProperties.SetName(tab, page.Title);
            }
        }
    }

    private async Task ConfirmAndCloseAsync()
    {
        try
        {
            // 沒有需要確認的事時確認會同步完成；先讓這次的關閉事件結束，關閉事件中再呼叫 Close 會被忽略，視窗就關不掉
            await Task.Yield();
            if (await _settings.ConfirmCloseAsync())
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
}
