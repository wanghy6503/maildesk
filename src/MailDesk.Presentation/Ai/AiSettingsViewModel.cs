using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Ai;

/// <summary>下拉選單的一個選項：值與顯示的文字。以值與文字比較相等，重新建立的選項仍能對應到選取的項目。</summary>
/// <typeparam name="T">值的型別。</typeparam>
/// <param name="Value">值。</param>
/// <param name="Text">顯示的文字。</param>
public sealed record AiOption<T>(T Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>
/// AI 管理視窗：分頁依 <see cref="AiSettingsPageIds.OrderOf"/> 排列（供應者與模型、功能與預算、資料外傳，以及之後加入的分頁）。
/// 開啟時以 <see cref="LoadAsync"/> 讀取每個分頁；關閉前以 <see cref="ConfirmCloseAsync"/> 逐頁詢問未儲存的變更。
/// </summary>
/// <remarks>只能在介面執行緒上使用；視窗關閉時呼叫 <see cref="Dispose"/>（取消進行中的工作、釋放分頁）。</remarks>
public sealed class AiSettingsViewModel : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private IAiSettingsPage? _selectedPage;
    private bool _disposed;

    /// <param name="pages">分頁的建立方式；每個開啟的視窗建立一次。</param>
    public AiSettingsViewModel(IEnumerable<AiSettingsPageFactory> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var context = new AiSettingsPageContext(() => Confirmations, ShowPage, _lifetime.Token);
        Pages = [.. pages.Select(create => create(context)).Select((page, index) => (page, index))
            .OrderBy(entry => AiSettingsPageIds.OrderOf(entry.page.Id))
            .ThenBy(entry => entry.index)
            .Select(entry => entry.page)];
        _selectedPage = Pages.Count > 0 ? Pages[0] : null;
    }

    public string Title { get; } = AiStrings.Get("Title");

    /// <summary>分頁清單的輔助名稱。</summary>
    public string PagesName { get; } = AiStrings.Get("Pages.Name");

    /// <summary>確認對話框（刪除、未儲存的變更、清除快取）；由承載者設定為顯示在 AI 管理視窗上的服務。</summary>
    public ConfirmationService? Confirmations { get; set; }

    /// <summary>分頁，依順序排列。</summary>
    public IReadOnlyList<IAiSettingsPage> Pages { get; }

    /// <summary>顯示中的分頁。</summary>
    public IAiSettingsPage? SelectedPage
    {
        get => _selectedPage;
        set => SetProperty(ref _selectedPage, value);
    }

    /// <summary>切到識別碼為 <paramref name="id"/> 的分頁；沒有這個分頁時不改變。</summary>
    public void ShowPage(string? id)
    {
        if (id is not null && Pages.FirstOrDefault(page => page.Id == id) is { } page)
        {
            SelectedPage = page;
        }
    }

    /// <summary>讀取每個分頁的資料，並切到 <paramref name="page"/>（有指定時）。</summary>
    public async Task LoadAsync(string? page = null)
    {
        ShowPage(page);
        foreach (IAiSettingsPage each in Pages)
        {
            if (_disposed)
            {
                return;
            }

            await each.LoadAsync();
        }
    }

    /// <summary>關閉前的確認：依序請每個分頁詢問它自己的未儲存變更；任何一頁取消就不關閉。</summary>
    /// <returns>可以關閉。</returns>
    public async Task<bool> ConfirmCloseAsync()
    {
        foreach (IAiSettingsPage page in Pages)
        {
            if (!await page.ConfirmLeaveAsync())
            {
                SelectedPage = page;
                return false;
            }
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        foreach (IAiSettingsPage page in Pages)
        {
            page.Dispose();
        }

        _lifetime.Dispose();
    }
}
