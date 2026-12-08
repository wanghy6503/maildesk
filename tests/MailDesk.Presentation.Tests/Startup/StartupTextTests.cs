using System.Globalization;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Tests.Startup;

/// <summary>啟動階段的訊息在兩種介面語言中給出的作法。</summary>
public sealed class StartupTextTests
{
    private const string LogsDirectory = @"C:\Users\someone\AppData\Local\MailDesk\logs";

    /// <summary>
    /// 資料庫比程式新時，新版建立的備份舊版不接受，所以不能建議以備份還原；
    /// 可行的作法是裝回較新的版本，或以另一個設定檔重新加入帳號，原本的設定檔保留不可重建的資料。
    /// </summary>
    [Theory]
    [InlineData("zh-TW", "備份", "設定檔")]
    [InlineData("en", "backup", "profile")]
    public void The_newer_database_message_offers_the_newer_version_or_another_profile_instead_of_a_backup(
        string culture,
        string backupWord,
        string profileWord)
    {
        string message = InCulture(CultureInfo.GetCultureInfo(culture), () => StartupText.MailDatabaseNewerMessage(LogsDirectory));

        Assert.Contains("--profile", message, StringComparison.Ordinal);
        Assert.Contains(profileWord, message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(backupWord, message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(LogsDirectory, message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_newer_database_message_is_translated()
    {
        string english = InCulture(InterfaceCulture.English, () => StartupText.MailDatabaseNewerMessage(LogsDirectory));
        string chinese = InCulture(InterfaceCulture.TraditionalChinese, () => StartupText.MailDatabaseNewerMessage(LogsDirectory));

        Assert.NotEqual(english, chinese);
    }

    private static T InCulture<T>(CultureInfo culture, Func<T> action)
    {
        CultureInfo original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = culture;
            return action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }
}
