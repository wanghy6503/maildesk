using System.Text;
using MailDesk.Desktop.Reading;
using MailDesk.Infrastructure.Profiles;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.ReadingPane;

/// <summary>
/// 匯出的行事曆檔與附件的「開啟」走同一個檔案存取：寫在設定檔目錄的開啟用暫存資料夾、內容與匯出的位元組相同，
/// 並帶有網際網路區域的來源標記（交給系統的預設程式之前）。
/// </summary>
public sealed class InviteExportFileTests : IDisposable
{
    private const string Calendar = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nMETHOD:REQUEST\r\nBEGIN:VEVENT\r\nUID:meeting-1@example.org\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-invite-export", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task An_exported_calendar_file_is_written_into_the_open_cache_with_the_internet_zone_mark()
    {
        var files = new WpfAttachmentFiles(ProfileLayout.Resolve(_root), NullLogger<WpfAttachmentFiles>.Instance);
        string folder = files.CreateOpenFolder();

        string path = await files.WriteAsync(
            folder,
            "產品週會.ics",
            async (stream, token) => await stream.WriteAsync(Encoding.UTF8.GetBytes(Calendar), token),
            TestContext.Current.CancellationToken);

        Assert.StartsWith(Path.Combine(_root, "cache", "open"), path, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("產品週會.ics", Path.GetFileName(path));
        Assert.Equal(Calendar, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Contains("ZoneId=3", await File.ReadAllTextAsync(path + ":Zone.Identifier", TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }
}
