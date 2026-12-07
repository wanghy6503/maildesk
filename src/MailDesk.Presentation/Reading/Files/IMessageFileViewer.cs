namespace MailDesk.Presentation.Reading.Files;

/// <summary>
/// 以獨立閱讀視窗開啟電腦上的 <c>.eml</c> 檔：內容經過與閱讀區相同的內容管線與資源政策，不寫入郵件資料庫。
/// 由啟動路由（命令列與第二次啟動的檔案參數）與「開啟 EML 檔」命令使用。只能在介面執行緒上呼叫。
/// </summary>
public interface IMessageFileViewer
{
    /// <summary>
    /// 讀取並開啟檔案。檔案不存在、無法讀取、超過大小上限或不是郵件時，以通知說明並回傳 <see langword="false"/>，不擲例外。
    /// </summary>
    /// <param name="path">檔案的絕對路徑。</param>
    /// <param name="cancellationToken">取消讀取。</param>
    Task<bool> OpenAsync(string path, CancellationToken cancellationToken = default);
}
