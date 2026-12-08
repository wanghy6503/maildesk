using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Startup;

/// <summary>啟動與結束階段的使用者可見文字：參數錯誤、郵件資料庫無法開啟與未處理例外的訊息。文字來自同名的資源檔。</summary>
public sealed class StartupText
{
    private static readonly StringTable Table = StringTable.For<StartupText>();

    private StartupText()
    {
    }

    public static string StartupRejectedTitle => Table["StartupRejectedTitle"];

    public static string UnhandledErrorTitle => Table["UnhandledErrorTitle"];

    public static string UnknownArgument(string argument) => Table.Format("UnknownArgument", argument);

    public static string OptionRequiresValue(string option) => Table.Format("OptionRequiresValue", option);

    public static string OptionTakesNoValue(string option) => Table.Format("OptionTakesNoValue", option);

    public static string ThemeValueNotRecognized(string option, string value) => Table.Format("ThemeValueNotRecognized", option, value);

    public static string ProfileDirectoryInvalid(string path) => Table.Format("ProfileDirectoryInvalid", path);

    /// <summary><c>--restart-after</c> 的值不是程序識別碼。</summary>
    public static string ProcessIdNotRecognized(string option, string value) => Table.Format("ProcessIdNotRecognized", option, value);

    /// <summary>位置參數（<c>mailto:</c> 網址或 <c>.eml</c> 檔案）超過一個；參數是多出來的那一個。</summary>
    public static string TooManyPositionalArguments(string argument) => Table.Format("TooManyPositionalArguments", argument);

    /// <summary><c>.eml</c> 檔案的路徑含有檔案系統不接受的字元。</summary>
    public static string MessageFileInvalid(string path) => Table.Format("MessageFileInvalid", path);

    /// <summary><c>mailto:</c> 網址之後還有參數。</summary>
    public static string ArgumentAfterMailtoLink => Table["ArgumentAfterMailtoLink"];

    /// <summary>新信、<c>mailto:</c> 網址與檔案同時指定了兩個以上。</summary>
    public static string ConflictingActions => Table["ConflictingActions"];

    /// <summary><c>--unregister</c> 與其他參數同時指定。</summary>
    public static string UnregisterWithOtherArguments => Table["UnregisterWithOtherArguments"];

    /// <summary>列出所有啟動錯誤的訊息；每個錯誤一行。</summary>
    public static string StartupRejectedMessage(IEnumerable<string> errors) =>
        Table.Format("StartupRejectedMessage", string.Join(Environment.NewLine, errors));

    public static string UnhandledErrorMessage(string logsDirectory) => Table.Format("UnhandledErrorMessage", logsDirectory);

    /// <summary>郵件資料庫由較新版本的應用程式寫入過，這個版本無法開啟。</summary>
    public static string MailDatabaseNewerMessage(string logsDirectory) => Table.Format("MailDatabaseNewerMessage", logsDirectory);

    /// <summary>郵件資料庫無法開啟或移轉：備份失敗、移轉失敗或檔案毀損。</summary>
    public static string MailDatabaseUnavailableMessage(string logsDirectory) => Table.Format("MailDatabaseUnavailableMessage", logsDirectory);

    /// <summary>找不到瀏覽器元件；附上官方下載頁的網址。</summary>
    public static string BrowserRuntimeMissingMessage(string downloadUri) => Table.Format("BrowserRuntimeMissingMessage", downloadUri);

    /// <summary>資料庫的原生元件無法載入。</summary>
    public static string DatabaseEngineUnavailableMessage => Table["DatabaseEngineUnavailableMessage"];

    /// <summary>設定檔目錄位於安裝根目錄之內，解除安裝會把資料一起刪掉。</summary>
    public static string ProfileInsideInstallRootMessage(string profileRoot) => Table.Format("ProfileInsideInstallRootMessage", profileRoot);

    /// <summary>前置檢查失敗時寫到標準錯誤的一行；自動化流程以結束代碼與這一行判斷。</summary>
    public static string StartupCheckLogLine(string failure) => Table.Format("StartupCheckLogLine", failure);
}
