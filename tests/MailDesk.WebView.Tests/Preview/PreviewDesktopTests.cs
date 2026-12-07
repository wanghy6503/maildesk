using System.Buffers.Binary;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.DesignSystem.Web;
using MailDesk.Desktop.Preview;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Preview;
using MailDesk.Presentation.Reading.Links;
using MailDesk.WebView.Tests.ReaderHosting;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.Preview;

/// <summary>
/// 附件預覽的桌面元件：圖片解碼器的像素上限（先讀尺寸、不解碼像素）、暫存資料夾的建立、刪除與啟動時的清除，
/// 以及預覽視窗的控制項（每種內容的顯示、Esc 關閉、左右鍵切換、關閉後刪除暫存檔）。不需要瀏覽器，視窗在螢幕範圍之外、不取得焦點。
/// </summary>
public sealed class PreviewDesktopTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MailDesk.WebView.Tests", $"preview-{Environment.ProcessId}-{Guid.NewGuid():N}");

    public PreviewDesktopTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public Task An_image_is_decoded_inside_the_application_and_frozen() => RegionApp.InvokeAsync(_ =>
    {
        string path = Path.Combine(_root, "small.png");
        File.WriteAllBytes(path, Png(4, 3));

        PreviewImage image = new WpfPreviewImageDecoder().Decode(path, AttachmentPreviewViewModel.MaxPixels);

        Assert.Null(image.Failure);
        BitmapSource source = Assert.IsAssignableFrom<BitmapSource>(image.Image);
        Assert.True(source.IsFrozen);
        Assert.Equal((4, 3), (image.Width, image.Height));
        return Task.CompletedTask;
    });

    [Fact]
    public Task An_image_whose_header_declares_more_than_the_pixel_limit_is_refused_without_decoding_its_pixels() => RegionApp.InvokeAsync(_ =>
    {
        // 沒有像素資料的 PNG：宣告 8001×8000（6,400.8 萬像素）；解碼像素就會失敗，所以 TooLarge 代表只讀了尺寸
        string path = Path.Combine(_root, "huge.png");
        File.WriteAllBytes(path, PngHeaderOnly(8001, 8000));
        string small = Path.Combine(_root, "small.png");
        File.WriteAllBytes(small, Png(4, 3));

        var decoder = new WpfPreviewImageDecoder();
        PreviewImage huge = decoder.Decode(path, AttachmentPreviewViewModel.MaxPixels);
        PreviewImage atLimit = decoder.Decode(small, maxPixels: 12);
        PreviewImage overLimit = decoder.Decode(small, maxPixels: 11);

        Assert.True(new FileInfo(path).Length < 100);
        Assert.Equal(PreviewImageFailure.TooLarge, huge.Failure);
        Assert.Equal((8001, 8000), (huge.Width, huge.Height));
        Assert.Null(huge.Image);

        // 上限本身是允許的：寬乘高等於上限時解碼，多一個像素就拒絕
        Assert.Null(atLimit.Failure);
        Assert.NotNull(atLimit.Image);
        Assert.Equal(PreviewImageFailure.TooLarge, overLimit.Failure);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Content_that_is_not_an_image_is_reported_unreadable() => RegionApp.InvokeAsync(_ =>
    {
        string path = Path.Combine(_root, "fake.png");
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>"));

        PreviewImage image = new WpfPreviewImageDecoder().Decode(path, AttachmentPreviewViewModel.MaxPixels);

        Assert.Equal(PreviewImageFailure.Unreadable, image.Failure);
        Assert.Null(image.Image);
        return Task.CompletedTask;
    });

    [Fact]
    public void Preview_temporary_folders_live_under_temp_preview_and_leftovers_are_removed_at_start()
    {
        string leftover = Path.Combine(_root, "temp", "preview", "0123456789abcdef");
        Directory.CreateDirectory(leftover);
        File.WriteAllText(Path.Combine(leftover, "attachment"), "x");
        File.WriteAllText(Path.Combine(_root, "temp", "preview", "stray"), "x");
        string backup = Path.Combine(_root, "temp", "backup-0123");
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup, "data"), "x");
        File.WriteAllText(Path.Combine(_root, "temp", "other.tmp"), "x");

        var files = new PreviewTempFiles(_root, NullLogger<PreviewTempFiles>.Instance);

        Assert.False(Directory.Exists(leftover));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_root, "temp", "preview")));
        Assert.True(File.Exists(Path.Combine(backup, "data")));
        Assert.True(File.Exists(Path.Combine(_root, "temp", "other.tmp")));

        string folder = files.CreateFolder();
        Assert.Equal(Path.Combine(_root, "temp", "preview"), Path.GetDirectoryName(folder));
        File.WriteAllText(Path.Combine(folder, "attachment"), "x");
        files.Delete(folder);
        Assert.False(Directory.Exists(folder));

        Assert.Throws<ArgumentException>(() => files.Delete(backup));
        Assert.True(Directory.Exists(backup));
    }

    [Fact]
    public Task The_window_shows_each_kind_switches_with_the_arrow_keys_and_closes_with_escape() => RegionApp.InvokeAsync(async theme =>
    {
        var parts = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["2"] = Png(4, 3),
            ["3"] = Encoding.UTF8.GetBytes("第二個附件的文字"),
        };
        var files = new PreviewTempFiles(_root, NullLogger<PreviewTempFiles>.Instance);
        var viewModel = new AttachmentPreviewViewModel(
            new AttachmentPreviewRequest(
                new MessageId(7),
                [new AttachmentPreviewItem("2", "photo.png", "image/png", 10), new AttachmentPreviewItem("3", "notes.txt", "text/plain", 10), new AttachmentPreviewItem("4", "budget.xlsx", "application/vnd.ms-excel", 10)],
                0,
                async (section, stream, progress, token) =>
                {
                    await stream.WriteAsync(parts[section], token);
                    return ContentOutcome.Completed;
                },
                _ => Task.CompletedTask,
                ShowsJunkMail: false),
            files,
            new WpfPreviewImageDecoder(),
            new Utf8Text());
        var window = new AttachmentPreviewWindow(
            viewModel,
            theme,
            new WebRegionEnvironmentOptions(Path.Combine(_root, "webview")),
            presenter => new LinkConfirmation(new ConfirmationService(presenter), new RecordingOpener(), new RecordingClipboard(), new TrustedLinkDomains(new InMemorySettingsStore())),
            NullLogger.Instance)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        try
        {
            await viewModel.LoadAsync();
            Assert.Equal(Visibility.Visible, Element(window, "ImageArea").Visibility);
            Assert.Equal(Visibility.Collapsed, Element(window, "TextView").Visibility);
            Assert.Equal(Visibility.Collapsed, Element(window, "Loading").Visibility);

            Press(window, Key.Right);
            await viewModel.CurrentLoad;
            Assert.Equal("notes.txt", viewModel.Title);
            Assert.Equal(Visibility.Visible, Element(window, "TextView").Visibility);
            Assert.Equal("第二個附件的文字", ((System.Windows.Controls.TextBox)Element(window, "TextView")).Text);
            Assert.Equal(Visibility.Collapsed, Element(window, "ImageArea").Visibility);

            Press(window, Key.Right);
            await viewModel.CurrentLoad;
            Assert.Equal(AttachmentPreviewState.Unavailable, viewModel.State);
            Assert.Equal(Visibility.Collapsed, Element(window, "TextView").Visibility);
            Assert.True(Element(window, "OpenButton").IsVisible);

            Press(window, Key.Left);
            await viewModel.CurrentLoad;
            Assert.Equal("notes.txt", viewModel.Title);
            string folder = Assert.Single(Directory.EnumerateDirectories(files.Root));

            Press(window, Key.Escape);
            Assert.True(closed);
            Assert.False(Directory.Exists(folder));
            Assert.Null(viewModel.Text);
        }
        finally
        {
            if (!closed)
            {
                window.Close();
            }
        }
    });

    private static FrameworkElement Element(Window window, string name) =>
        (FrameworkElement)(window.FindName(name) ?? throw new InvalidOperationException($"The window has no element named '{name}'."));

    /// <summary>把按鍵事件直接引發在視窗上（不是作業系統的輸入，不需要前景）。</summary>
    private static void Press(Window window, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(window) ?? throw new InvalidOperationException("The window is not shown.");
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    private static byte[] Png(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        Array.Fill<byte>(pixels, 0x80);
        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>簽章、IHDR、空的 IDAT 與 IEND：宣告尺寸但沒有任何像素資料的 PNG。</summary>
    private static byte[] PngHeaderOnly(int width, int height)
    {
        using var stream = new MemoryStream();
        stream.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        Chunk(stream, "IHDR", header);

        // 一個空的壓縮資料流：格式完整，但沒有任何像素
        Chunk(stream, "IDAT", [0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01]);
        Chunk(stream, "IEND", []);
        return stream.ToArray();
    }

    private static void Chunk(Stream stream, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        stream.Write(length);
        byte[] typeAndData = [.. Encoding.ASCII.GetBytes(type), .. data];
        stream.Write(typeAndData);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(typeAndData));
        stream.Write(crc);
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }

    private sealed class Utf8Text : IAttachmentTextReader
    {
        public Task<string?> GetDeclaredCharsetAsync(MessageId message, string section, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public string Decode(ReadOnlySpan<byte> content, string? declaredCharset, MessageId message, string section) => Encoding.UTF8.GetString(content);
    }
}
