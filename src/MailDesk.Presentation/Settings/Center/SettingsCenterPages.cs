using System.ComponentModel;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Settings.Center;

/// <summary>設定中心左側的分類，依宣告的順序排列。</summary>
public enum SettingsCategory
{
    General,
    AccountsAndIdentities,
    AppearanceAndLayout,
    ReadingAndChineseDisplay,
    ComposeAndSending,
    NotificationsAndReminders,
    Shortcuts,
    Rules,
    Ai,
    DataAndMaintenance,
    About,
}

/// <summary>
/// 設定中心可以搜尋到的一個設定項目。搜尋比對標題、說明與關鍵字；選擇結果時設定中心切到所在的頁面，
/// 捲動到檢視中以 <see cref="ItemId"/> 標示的元素並短暫標示它。
/// </summary>
/// <param name="ItemId">頁面內唯一的項目識別碼（英文、不含空白），檢視以同一個值標示對應的元素。</param>
/// <param name="Title">項目的標題（已在地化），與頁面上顯示的標題相同。</param>
/// <param name="Description">一句說明（已在地化），與頁面上顯示的說明相同。</param>
/// <param name="Keywords">額外的搜尋關鍵字（已在地化，可以是空的），例如同義詞與舊名稱。</param>
public sealed record SettingsSearchEntry(string ItemId, string Title, string Description, IReadOnlyList<string> Keywords);

/// <summary>
/// 設定中心的一個頁面在登錄時就要提供的資料：不建立頁面也能排列分類與搜尋。
/// </summary>
/// <param name="Id">頁面識別碼（英文、不含空白），在整個設定中心唯一；<see cref="ISettingsCenterLauncher.Open"/> 以它切換頁面，也是自動化識別碼的一部分。</param>
/// <param name="Category">所在的分類。</param>
/// <param name="Order">同一個分類中的排列順序，小的在前；相同時依登錄的先後。</param>
/// <param name="Title">頁面的標題；每次需要時呼叫，取得目前介面語言的文字。</param>
/// <param name="SearchEntries">頁面上可以搜尋的項目；每次搜尋時呼叫，結果不必快取。</param>
public sealed record SettingsCenterPageDescriptor(
    string Id,
    SettingsCategory Category,
    int Order,
    Func<string> Title,
    Func<IReadOnlyList<SettingsSearchEntry>> SearchEntries);

/// <summary>
/// 設定中心的一個頁面（ViewModel）。頁面在第一次顯示時建立，設定中心關閉時釋放；只能在介面執行緒上使用。
/// 變更立即生效並保存，頁面沒有「套用」按鈕。
/// </summary>
/// <remarks>
/// <para>新增頁面的做法：</para>
/// <list type="number">
/// <item>在 Presentation 寫頁面的 ViewModel 實作這個介面，介面文字放在自己的資源檔；設定項目的標題與說明同時提供給
/// <see cref="SettingsCenterPageDescriptor.SearchEntries"/>。</item>
/// <item>在 Desktop 寫頁面的檢視（<c>UserControl</c>，資料內容就是頁面的 ViewModel），每個可以搜尋的項目的外框元素以附加屬性
/// <c>SettingsCenter.ItemId</c> 標示與 <see cref="SettingsSearchEntry.ItemId"/> 相同的值。</item>
/// <item>在自己的註冊方法中呼叫桌面程式的 <c>services.AddSettingsCenterPage&lt;TPage, TView&gt;(descriptor, (provider, context) =&gt; new TPage(...))</c>。</item>
/// </list>
/// </remarks>
public interface ISettingsCenterPage : INotifyPropertyChanged, IDisposable
{
    /// <summary>與登錄時的 <see cref="SettingsCenterPageDescriptor.Id"/> 相同。</summary>
    string Id { get; }

    /// <summary>第一次顯示時呼叫一次：讀取頁面需要的資料。失敗由頁面自己就地說明，這個工作不應以例外結束。</summary>
    Task LoadAsync();

    /// <summary>離開頁面或關閉設定中心之前呼叫：有進行中的動作（例如備份）時詢問；傳回可以離開。</summary>
    Task<bool> ConfirmLeaveAsync();
}

/// <summary>
/// 頁面可以選擇實作：讓深連結與搜尋結果不只捲動到項目，而是真的選取它。
/// </summary>
/// <remarks>
/// 設定中心預設的做法是在檢視中找到標示了該項目識別碼的元素、捲動過去並把焦點放在其中第一個可以操作的控制項。
/// 項目本身是清單中的一列（例如某個帳號或某條規則）時，那個元素要先被選取才會存在，或者選取才是使用者期待的結果；
/// 這時頁面實作這個介面自己處理。沒有實作的頁面照常運作。
/// </remarks>
public interface ISettingsCenterItemTarget
{
    /// <summary>把要求的項目設為頁面目前的項目；傳回頁面是否認得這個項目。認得時設定中心仍會捲動到它並短暫標示。</summary>
    bool ShowItem(string itemId);
}

/// <summary>頁面從設定中心取得的環境。</summary>
public sealed class SettingsCenterPageContext
{
    private readonly Func<ConfirmationService?> _confirmations;
    private readonly Action<string, string?> _showPage;

    /// <param name="confirmations">目前的確認對話框服務（視窗建立之後才設定）。</param>
    /// <param name="showPage">切到另一個頁面，並可以指定要捲動到的項目。</param>
    /// <param name="lifetime">設定中心關閉時取消。</param>
    public SettingsCenterPageContext(Func<ConfirmationService?> confirmations, Action<string, string?> showPage, CancellationToken lifetime)
    {
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(showPage);
        _confirmations = confirmations;
        _showPage = showPage;
        Lifetime = lifetime;
    }

    /// <summary>顯示在設定中心上的確認對話框；視窗還沒有承載時為 <see langword="null"/>。</summary>
    public ConfirmationService? Confirmations => _confirmations();

    /// <summary>設定中心關閉時取消；頁面的讀取、寫入與長時間的動作以它取消。</summary>
    public CancellationToken Lifetime { get; }

    /// <summary>切到另一個頁面；<paramref name="itemId"/> 不是 <see langword="null"/> 時捲動到該項目並短暫標示。</summary>
    public void ShowPage(string pageId, string? itemId = null) => _showPage(pageId, itemId);
}

/// <summary>
/// 開啟設定中心（一個獨立視窗），由桌面程式實作。整個程序同時最多一個；已開啟時啟用它並切到要求的頁面。
/// 只能在介面執行緒上呼叫。
/// </summary>
public interface ISettingsCenterLauncher
{
    /// <summary>開啟（或啟用）設定中心。</summary>
    /// <param name="pageId">要顯示的頁面；<see langword="null"/> 或不存在時，新開啟的視窗顯示第一個分類的第一個頁面，已開啟的視窗維持原本的頁面。</param>
    /// <param name="itemId">頁面中要捲動到並短暫標示的項目；<see langword="null"/> 時不捲動。</param>
    void Open(string? pageId = null, string? itemId = null);
}
