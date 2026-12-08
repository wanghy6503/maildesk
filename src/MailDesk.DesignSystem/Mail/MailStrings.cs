using System.Globalization;
using System.Resources;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 郵件元件本身固有的文字（例如「未讀」「有附件」與按鈕的輔助名稱），來自同名的資源檔。
/// 屬於內容的文字（寄件者、主旨、命令名稱）由呼叫端以屬性提供，不在這裡。
/// 樣板以 <c>x:Static</c> 參考這裡的屬性；語言由目前執行緒的介面文化決定。
/// </summary>
public static class MailStrings
{
    private static readonly ResourceManager Resources = new(typeof(MailStrings).FullName!, typeof(MailStrings).Assembly);

    public static string NoSubject => Get(nameof(NoSubject));

    public static string Draft => Get(nameof(Draft));

    /// <summary>草稿的衝突副本的標示。</summary>
    public static string ConflictDraft => Get(nameof(ConflictDraft));

    public static string HasAttachment => Get(nameof(HasAttachment));

    public static string Starred => Get(nameof(Starred));

    public static string PendingSync => Get(nameof(PendingSync));

    public static string NeedsAttention => Get(nameof(NeedsAttention));

    public static string SelectItem => Get(nameof(SelectItem));

    public static string SearchInput => Get(nameof(SearchInput));

    public static string SearchClear => Get(nameof(SearchClear));

    public static string SearchBusy => Get(nameof(SearchBusy));

    public static string SearchSuggestions => Get(nameof(SearchSuggestions));

    /// <summary>搜尋欄中篩選與條件 chip 的清單。</summary>
    public static string SearchConditions => Get(nameof(SearchConditions));

    public static string Remove => Get(nameof(Remove));

    public static string ClearSelection => Get(nameof(ClearSelection));

    public static string AttachmentDangerous => Get(nameof(AttachmentDangerous));

    public static string NoticeDismiss => Get(nameof(NoticeDismiss));

    public static string Expand => Get(nameof(Expand));

    public static string Collapse => Get(nameof(Collapse));

    /// <exception cref="MissingManifestResourceException">索引鍵不存在；缺少的文字是程式錯誤，不以索引鍵代替顯示。</exception>
    public static string Get(string key) =>
        Resources.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{Resources.BaseName}'.");

    public static string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    /// <summary>以在地化的分隔符號連接成立的項目，略過空白的項目；輔助名稱以這個方式組成。</summary>
    public static string Join(IEnumerable<string?> parts) =>
        string.Join(Get("ListSeparator"), parts.Where(part => !string.IsNullOrWhiteSpace(part)));
}
