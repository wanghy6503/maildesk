namespace MailDesk.Gallery;

/// <summary>
/// 輸出截圖時需要多個畫面狀態（例如遮罩開啟），或需要先等非同步工作完成（例如網頁內容載入）的頁面實作這個介面。
/// 每一組外觀設定套用之後，輸出流程依序以每個狀態呼叫 <see cref="ShowExportStateAsync"/>，工作完成後才截圖。
/// 第一個狀態的檔名與一般頁面相同，其餘狀態在檔名最後加上 <c>_狀態名稱</c>。
/// </summary>
public interface IGalleryExportStates
{
    /// <summary>狀態名稱，只能是小寫英文字母、數字與連字號。</summary>
    IReadOnlyList<string> ExportStates { get; }

    /// <summary>把頁面切換到指定的狀態；工作完成時畫面已經可以截圖。</summary>
    Task ShowExportStateAsync(string state);
}
