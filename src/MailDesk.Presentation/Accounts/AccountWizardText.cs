using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;

namespace MailDesk.Presentation.Accounts;

/// <summary>把帳號用例的結果與列舉對應到資源檔的文字。資源鍵由列舉的名稱組成，新增列舉值時必須在兩份資源檔加入同名項目。</summary>
internal static class AccountWizardText
{
    public static string Get(string key) => AccountWizardStrings.Table[key];

    public static string Format(string key, params object?[] arguments) => AccountWizardStrings.Table.Format(key, arguments);

    /// <summary>錯誤發生了什麼。</summary>
    public static string ErrorReason(MailErrorReason reason) => Get("ErrorReason_" + Name(reason));

    /// <summary>使用者可以怎麼做。</summary>
    public static string ErrorAdvice(MailErrorReason reason) => Get("ErrorAdvice_" + Name(reason));

    public static string ImportProblem(OAuthClientImportProblem problem) => Get("ImportProblem_" + Name(problem));

    public static string Security(ConnectionSecurity security) => Get("Security_" + Name(security));

    public static string ProviderHelp(MailProviderDescriptor provider) => Get(provider.SetupHelpResourceKey);

    /// <summary>作業系統驗證憑證時發現的問題，以清單分隔符號串接；沒有問題時是空字串。</summary>
    public static string CertificateProblems(CertificateProblems problems) => string.Join(
        Get("ListSeparator"),
        Enum.GetValues<CertificateProblems>()
            .Where(flag => flag != Core.Accounts.CertificateProblems.None && problems.HasFlag(flag))
            .Select(flag => Get("CertificateProblem_" + Name(flag))));

    /// <summary>以兩個十六進位字元一組、冒號分隔的大寫形式呈現指紋，方便與其他工具顯示的值逐段比對。</summary>
    public static string Fingerprint(string sha256) => string.Join(
        ':',
        Enumerable.Range(0, sha256.Length / 2).Select(index => sha256.Substring(index * 2, 2).ToUpperInvariant()));

    /// <summary>以使用者所在時區的日期呈現有效期間。</summary>
    public static string Validity(DateTimeOffset notBefore, DateTimeOffset notAfter, TimeZoneInfo zone) => Format(
        "CertificateValidityRange",
        TimeZoneInfo.ConvertTime(notBefore, zone).ToString("d", CultureInfo.CurrentCulture),
        TimeZoneInfo.ConvertTime(notAfter, zone).ToString("d", CultureInfo.CurrentCulture));

    // 列舉值的名稱是資源鍵的一部分；未定義的值沒有對應的文字，屬於程式錯誤
    private static string Name<T>(T value)
        where T : struct, Enum =>
        Enum.IsDefined(value) ? value.ToString() : throw new ArgumentOutOfRangeException(nameof(value), value, "The value has no interface text.");
}
