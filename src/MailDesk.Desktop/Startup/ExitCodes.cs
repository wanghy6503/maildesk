namespace MailDesk.Desktop.Startup;

/// <summary>行程的結束代碼。自動化流程依這些數值判斷啟動是否成功，數值一經發布就不再變動。</summary>
internal static class ExitCodes
{
    public const int Success = 0;

    /// <summary>發生未處理的例外，應用程式已記錄並結束。</summary>
    public const int UnhandledError = 1;

    /// <summary>啟動參數無法辨識或設定檔目錄不合法；沒有建立或修改任何資料。</summary>
    public const int InvalidArguments = 2;

    /// <summary>同一個設定檔已有執行個體在執行，但它沒有在時限內回應。</summary>
    public const int RunningInstanceDidNotRespond = 3;
}
