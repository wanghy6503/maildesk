namespace MailDesk.Gallery;

/// <summary>
/// 標示一個 <see cref="System.Windows.Controls.UserControl"/> 是 Gallery 的頁面。Gallery 以反射找出所有帶這個屬性的型別，
/// 不需要任何註冊檔。分類依其中頁面的最小 <see cref="Order"/> 排列，同一分類內的頁面依 <see cref="Order"/> 排列。
/// </summary>
/// <param name="id">穩定的頁面識別字，用在截圖的檔名與命令列的頁面篩選；只能是小寫英文字母、數字與連字號。</param>
/// <param name="category">左側清單中的分類名稱。</param>
/// <param name="title">左側清單中的頁面標題。</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class GalleryPageAttribute(string id, string category, string title) : Attribute
{
    public string Id { get; } = id;

    public string Category { get; } = category;

    public string Title { get; } = title;

    public int Order { get; set; }

    /// <summary>
    /// 輸出截圖時擷取整個 Gallery 視窗，而不是只在離屏繪製頁面。
    /// 含網頁內容（獨立子視窗）的頁面必須設定，因為離屏繪製看不到子視窗。
    /// </summary>
    public bool CaptureFromWindow { get; set; }
}
