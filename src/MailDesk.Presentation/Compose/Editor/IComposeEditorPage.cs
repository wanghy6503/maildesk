namespace MailDesk.Presentation.Compose.Editor;

/// <summary>編輯器頁面送來的一則訊息，來源已確認是編輯器頁面自己。</summary>
/// <param name="Json">訊息的 JSON 文字。</param>
/// <param name="FilePaths">隨訊息附上的檔案物件的路徑（只有拖入檔案時有），依附上的順序。</param>
public sealed record ComposeEditorPageMessage(string Json, IReadOnlyList<string> FilePaths);

/// <summary>
/// 承載編輯器頁面的一方（桌面程式中是 WebView2 的網頁區），由 <see cref="ComposeEditorConnection"/> 使用。
/// 只負責載入頁面、傳遞訊息與鍵盤焦點；協定由連線處理。所有成員與事件都在介面執行緒上，
/// 事件不得在瀏覽器的回呼中同步引發（連線在處理常式中會送出訊息與完成工作）。
/// </summary>
public interface IComposeEditorPage
{
    /// <summary>現在可以載入頁面（瀏覽器已建立而且沒有失效）。</summary>
    bool IsAvailable { get; }

    /// <summary>可以載入頁面了：瀏覽器第一次建立、重新建立，或渲染程序當掉之後。之前的頁面內容都已不在。</summary>
    event EventHandler? Available;

    /// <summary>頁面不在了（網頁區卸載、程序結束）。</summary>
    event EventHandler<ComposeEditorPageLost>? Lost;

    /// <summary>頁面送來一則訊息。</summary>
    event EventHandler<ComposeEditorPageMessage>? MessageReceived;

    /// <summary>以指定的工作階段載入一份新的編輯器頁面，取代目前的頁面；頁面網址帶這個工作階段。不能載入時不做任何事。</summary>
    void Load(string session);

    /// <summary>把一則訊息（JSON 文字）送給目前的頁面；頁面不在時傳回 <see langword="false"/>。</summary>
    bool Post(string json);

    /// <summary>把鍵盤焦點移到承載頁面的控制項。</summary>
    void FocusContent();
}
