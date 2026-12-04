using MailDesk.Core.Reading;

namespace MailDesk.Core.Tests.Reading;

public sealed class AttachmentFileNameTests
{
    private const string Fallback = "attachment.bin";

    [Theory]
    // 路徑穿越：只取最後一段
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("..\\..\\Windows\\System32\\evil.dll", "evil.dll")]
    [InlineData("C:\\temp\\report.pdf", "report.pdf")]
    [InlineData("/absolute/path/report.pdf", "report.pdf")]
    // 保留名稱：主檔名是裝置名稱時前面加底線
    [InlineData("CON", "_CON")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("COM9.tar.gz", "_COM9.tar.gz")]
    [InlineData("LPT0", "_LPT0")]
    [InlineData("NUL.PDF", "_NUL.PDF")]
    [InlineData("console.txt", "console.txt")]
    // 雙向格式字元與控制字元
    [InlineData("invoice\u202Efdp.exe", "invoicefdp.exe")]
    [InlineData("note\u200E\u2066\u2069.txt", "note.txt")]
    [InlineData("a\u0000b\u001Fc\u007F.txt", "abc.txt")]
    // 不能用於檔名的字元換成底線
    [InlineData("a<b>c:d\"e|f?g*h.txt", "a_b_c_d_e_f_g_h.txt")]
    // 結尾的點與空白
    [InlineData("report.pdf...", "report.pdf")]
    [InlineData("report.pdf   ", "report.pdf")]
    [InlineData("  report.pdf . ", "report.pdf")]
    // 空白與只剩點時改用預設名稱
    [InlineData("", Fallback)]
    [InlineData("   ", Fallback)]
    [InlineData("...", Fallback)]
    [InlineData("/", Fallback)]
    [InlineData(null, Fallback)]
    public void A_file_name_written_to_disk_is_sanitized(string? fileName, string expected) =>
        Assert.Equal(expected, AttachmentFileNames.ForDisk(fileName, Fallback));

    [Fact]
    public void A_decomposed_name_is_normalized_to_composed_form()
    {
        string decomposed = "me\u0301moire.txt";

        string result = AttachmentFileNames.ForDisk(decomposed, Fallback);

        Assert.Equal("m\u00E9moire.txt", result);
    }

    [Fact]
    public void A_long_name_is_truncated_and_keeps_its_extension()
    {
        string name = new string('a', 400) + ".pdf";

        string result = AttachmentFileNames.ForDisk(name, Fallback);

        Assert.Equal(AttachmentFileNames.MaxLength, result.Length);
        Assert.EndsWith(".pdf", result, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_whose_extension_alone_exceeds_the_limit_is_simply_truncated()
    {
        string name = "a." + new string('b', 400);

        string result = AttachmentFileNames.ForDisk(name, Fallback);

        Assert.Equal(AttachmentFileNames.MaxLength, result.Length);
    }

    [Fact]
    public void An_existing_name_is_numbered_instead_of_overwritten()
    {
        HashSet<string> taken = ["report.pdf", "report (2).pdf"];

        Assert.Equal("report (3).pdf", AttachmentFileNames.Unique("report.pdf", taken.Contains));
        Assert.Equal("notes.txt", AttachmentFileNames.Unique("notes.txt", taken.Contains));
    }

    [Fact]
    public void Numbering_a_long_name_keeps_it_within_the_limit()
    {
        string name = new string('a', AttachmentFileNames.MaxLength - 4) + ".pdf";

        string result = AttachmentFileNames.Unique(name, candidate => candidate == name);

        Assert.True(result.Length <= AttachmentFileNames.MaxLength);
        Assert.EndsWith(" (2).pdf", result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("setup.exe", true)]
    [InlineData("SETUP.EXE", true)]
    [InlineData("macro.docm", true)]
    [InlineData("script.PS1", true)]
    [InlineData("shortcut.lnk", true)]
    [InlineData("image.iso", true)]
    [InlineData("installer.msi", true)]
    [InlineData("legacy.doc", true)]
    [InlineData("report.pdf", false)]
    [InlineData("report.docx", false)]
    [InlineData("photo.png", false)]
    [InlineData("archive.zip", false)]
    [InlineData("noextension", false)]
    [InlineData(null, false)]
    public void Dangerous_types_are_decided_by_the_real_extension(string? fileName, bool expected) =>
        Assert.Equal(expected, AttachmentFileNames.IsDangerous(fileName));

    [Fact]
    public void A_name_disguised_by_a_bidi_character_reports_its_real_extension()
    {
        // 顯示上看起來以 .pdf 結尾，實際的副檔名是 .exe
        string disguised = "invoice\u202Efdp.exe";

        Assert.Equal(".exe", AttachmentFileNames.ActualExtension(disguised));
        Assert.True(AttachmentFileNames.IsDangerous(disguised));
    }

    [Theory]
    [InlineData("application/pdf", "附件.pdf")]
    [InlineData("image/png", "附件.png")]
    [InlineData("message/rfc822", "附件.eml")]
    [InlineData("application/octet-stream", "附件.bin")]
    [InlineData("TEXT/PLAIN; charset=utf-8", "附件.txt")]
    [InlineData(null, "附件.bin")]
    public void A_part_without_a_file_name_gets_an_extension_from_its_type(string? contentType, string expected) =>
        Assert.Equal(expected, AttachmentFileNames.DefaultName("附件", contentType));

    [Fact]
    public void The_displayed_name_only_drops_characters_that_hide_the_real_name()
    {
        Assert.Equal("報告.pdf", AttachmentFileNames.ForDisplay("  報告\u202E.pdf  "));
        Assert.Equal("a/b.txt", AttachmentFileNames.ForDisplay("a/b.txt"));
        Assert.Equal(string.Empty, AttachmentFileNames.ForDisplay(null));
    }
}
