using MailDesk.Core.LocalArchive;

namespace MailDesk.Core.Tests.LocalArchive;

/// <summary>
/// 匯出檔名：由主旨產生合法的 Windows 檔名（移除不允許的字元、合併空白、限制長度、避開裝置名稱），
/// 同一個資料夾中已被使用時依序加上序號。
/// </summary>
public sealed class ExportFileNamesTests
{
    [Theory]
    [InlineData("Quarterly report", "Quarterly report")]
    [InlineData("Re: Q3 <draft> \"final\" a/b\\c|d?e*", "Re Q3 draft final a b c d e")]
    [InlineData("  tabs\tand\r\nnewlines  ", "tabs and newlines")]
    [InlineData("ends with dots...", "ends with dots")]
    [InlineData("會議紀錄：第三季", "會議紀錄：第三季")]
    public void The_subject_becomes_a_valid_file_name(string subject, string expected) =>
        Assert.Equal(expected, ExportFileNames.ForSubject(subject, "Mail"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("???")]
    [InlineData("...")]
    [InlineData("CON")]
    [InlineData("lpt1")]
    [InlineData("NUL.tar")]
    [InlineData("aux .notes")]
    public void An_empty_or_reserved_subject_uses_the_fallback(string? subject) =>
        Assert.Equal("Mail", ExportFileNames.ForSubject(subject, "Mail"));

    [Fact]
    public void A_long_subject_is_cut_without_splitting_a_surrogate_pair()
    {
        string emoji = char.ConvertFromUtf32(0x1F600);
        string subject = new string('a', ExportFileNames.MaxLength - 1) + emoji + "tail";

        string name = ExportFileNames.ForSubject(subject, "Mail");

        Assert.Equal(new string('a', ExportFileNames.MaxLength - 1), name);
        Assert.Equal(ExportFileNames.MaxLength, ExportFileNames.ForSubject(new string('b', 500), "Mail").Length);
    }

    [Fact]
    public void A_taken_name_gets_the_next_free_number_ignoring_case()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Report.eml", "report (2).EML" };

        Assert.Equal("Report (3).eml", ExportFileNames.Unique("Report", ".eml", taken.Contains));
        Assert.Equal("Other.eml", ExportFileNames.Unique("Other", ".eml", taken.Contains));
    }
}
