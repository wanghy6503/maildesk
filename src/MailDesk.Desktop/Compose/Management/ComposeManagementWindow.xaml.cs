using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Desktop.Compose.Management;

/// <summary>
/// 寄件身分、簽名與範本的管理視窗。簽名與範本的編輯器以撰寫編輯器的主機建立（同一個信任區）；確認對話框顯示在這個視窗上。
/// 關閉前有未保存的修改時逐頁確認放棄。
/// </summary>
internal sealed partial class ComposeManagementWindow : IConfirmationPresenter
{
    private readonly ComposeManagementViewModel _management;
    private readonly Action<Task> _watch;
    private bool _closeAllowed;
    private bool _closing;

    /// <param name="management">管理介面的檢視模型；視窗關閉時釋放。</param>
    /// <param name="editorHost">撰寫編輯器的主機。</param>
    /// <param name="watch">觀察背景工作（失敗只記錄）。</param>
    public ComposeManagementWindow(ComposeManagementViewModel management, ComposeEditorHost editorHost, Action<Task> watch)
    {
        ArgumentNullException.ThrowIfNull(management);
        ArgumentNullException.ThrowIfNull(editorHost);
        ArgumentNullException.ThrowIfNull(watch);
        _management = management;
        _watch = watch;
        InitializeComponent();
        DataContext = management;
        management.Confirmations = new ConfirmationService(this);

        var identities = new ListCollectionView(management.Identities.Items);
        identities.GroupDescriptions.Add(new PropertyGroupDescription(nameof(IdentityItem.AccountText)));
        IdentityList.ItemsSource = identities;
        SignatureEditor.Initialize(management.Signatures, editorHost, "MailDesk.ComposeManagement.Signatures", watch);
        TemplateEditor.Initialize(management.Templates, editorHost, "MailDesk.ComposeManagement.Templates", watch);
        management.PropertyChanged += OnManagementChanged;
        ShowPage(management.Page);
    }

    public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog) => DialogConfirmations.ShowAsync(Dialogs, dialog);

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeAllowed)
        {
            return;
        }

        // 確認是非同步的：先取消這次關閉，確認可以放棄之後再關閉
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
        _management.PropertyChanged -= OnManagementChanged;
        SignatureEditor.Release();
        TemplateEditor.Release();
        _management.Dispose();
    }

    private async Task ConfirmAndCloseAsync()
    {
        try
        {
            // 沒有需要確認的事時確認會同步完成；先讓這次的關閉事件結束，關閉事件中再呼叫 Close 會被忽略，視窗就關不掉
            await Task.Yield();
            if (await _management.ConfirmCloseAsync())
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

    private void OnManagementChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ComposeManagementViewModel.Page))
        {
            ShowPage(_management.Page);
        }
    }

    private void ShowPage(ComposeManagementPage page) =>
        Pages.SelectedItem = page switch
        {
            ComposeManagementPage.Signatures => SignaturesTab,
            ComposeManagementPage.Templates => TemplatesTab,
            _ => IdentitiesTab,
        };

    private void OnPageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, Pages))
        {
            return;
        }

        _management.Page = Pages.SelectedItem switch
        {
            TabItem tab when ReferenceEquals(tab, SignaturesTab) => ComposeManagementPage.Signatures,
            TabItem tab when ReferenceEquals(tab, TemplatesTab) => ComposeManagementPage.Templates,
            _ => ComposeManagementPage.Identities,
        };
    }
}

/// <summary>布林值反轉：<see cref="Instance"/> 傳回相反的布林值，<see cref="Hidden"/> 在值為是時收起、否時顯示。</summary>
internal sealed class InverseBooleanConverter : IValueConverter
{
    private readonly bool _toVisibility;

    private InverseBooleanConverter(bool toVisibility) => _toVisibility = toVisibility;

    public static InverseBooleanConverter Instance { get; } = new(toVisibility: false);

    public static InverseBooleanConverter Hidden { get; } = new(toVisibility: true);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is true;
        return _toVisibility ? (flag ? Visibility.Collapsed : Visibility.Visible) : !flag;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        _toVisibility ? value is not Visibility.Visible : value is not true;
}
