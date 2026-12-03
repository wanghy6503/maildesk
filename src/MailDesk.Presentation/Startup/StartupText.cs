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

    /// <summary>列出所有啟動錯誤的訊息；每個錯誤一行。</summary>
    public static string StartupRejectedMessage(IEnumerable<string> errors) =>
        Table.Format("StartupRejectedMessage", string.Join(Environment.NewLine, errors));

    public static string UnhandledErrorMessage(string logsDirectory) => Table.Format("UnhandledErrorMessage", logsDirectory);

    /// <summary>郵件資料庫由較新版本的應用程式寫入過，這個版本無法開啟。</summary>
    public static string MailDatabaseNewerMessage(string logsDirectory) => Table.Format("MailDatabaseNewerMessage", logsDirectory);

    /// <summary>郵件資料庫無法開啟或移轉：備份失敗、移轉失敗或檔案毀損。</summary>
    public static string MailDatabaseUnavailableMessage(string logsDirectory) => Table.Format("MailDatabaseUnavailableMessage", logsDirectory);
}
