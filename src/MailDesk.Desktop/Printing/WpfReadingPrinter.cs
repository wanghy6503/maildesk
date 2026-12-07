using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Interop;
using MailDesk.DesignSystem.Web;
using MailDesk.Presentation.Printing;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace MailDesk.Desktop.Printing;

/// <summary>
/// 一個視窗的列印：列印主機建立在這個視窗之下，列印對話框與存檔對話框都屬於它；視窗關閉時關閉列印主機。
/// PDF 先寫到目的地旁的隨機名稱，完成後才取代目的地，失敗時刪除，所以不會留下寫到一半的檔案，也不會毀掉原本的同名檔案。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed partial class WpfReadingPrinter : IReadingPrinter, IDisposable
{
    private readonly Func<Window?> _owner;
    private readonly PrintHost _host;
    private readonly ILogger _logger;

    /// <param name="owner">擁有者視窗；還沒有時傳回 <see langword="null"/>（列印失敗）。</param>
    /// <param name="environment">閱讀區的瀏覽器環境。</param>
    /// <param name="logger">只記錄種類，不記錄內容與路徑。</param>
    public WpfReadingPrinter(Func<Window?> owner, WebRegionEnvironmentOptions environment, ILogger<WpfReadingPrinter> logger)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(logger);
        _owner = owner;
        _host = new PrintHost(environment, logger);
        _logger = logger;
    }

    /// <summary>以這個視窗為擁有者建立，並在視窗關閉時關閉列印主機。</summary>
    public static WpfReadingPrinter For(Window window, WebRegionEnvironmentOptions environment, ILogger<WpfReadingPrinter> logger)
    {
        ArgumentNullException.ThrowIfNull(window);
        var printer = new WpfReadingPrinter(() => window, environment, logger);
        window.Closed += (_, _) => printer.Dispose();
        return printer;
    }

    /// <inheritdoc/>
    public async Task<PrintOutcome> PrintAsync(string document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Handle() is { } owner
            ? await _host.ShowPrintDialogAsync(owner, document, cancellationToken).ConfigureAwait(true)
            : PrintOutcome.Failed;
    }

    /// <inheritdoc/>
    public string? ChoosePdfFile(string suggestedFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suggestedFileName);
        var dialog = new SaveFileDialog
        {
            FileName = suggestedFileName,
            DefaultExt = ".pdf",
            Filter = "PDF|*.pdf",
            AddExtension = true,
            OverwritePrompt = true,
        };
        return dialog.ShowDialog(_owner()) == true ? dialog.FileName : null;
    }

    /// <inheritdoc/>
    public async Task<PrintOutcome> SaveAsPdfAsync(string document, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Handle() is not { } owner || await _host.PrintToPdfAsync(owner, document, cancellationToken).ConfigureAwait(true) is not { } pdf)
        {
            return PrintOutcome.Failed;
        }

        return await WriteAsync(path, pdf, cancellationToken).ConfigureAwait(true) ? PrintOutcome.Saved : PrintOutcome.Failed;
    }

    /// <summary>先寫到同一個資料夾中的隨機名稱，完成後取代目的地；任何一步失敗都刪除寫到一半的檔案。</summary>
    internal async Task<bool> WriteAsync(string path, byte[] pdf, CancellationToken cancellationToken)
    {
        string full = Path.GetFullPath(path);
        string partial = Path.Combine(Path.GetDirectoryName(full) ?? string.Empty, $".{RandomNumberGenerator.GetHexString(16, lowercase: true)}.pdf.partial");
        try
        {
            await File.WriteAllBytesAsync(partial, pdf, cancellationToken).ConfigureAwait(true);
            File.Move(partial, full, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            WriteFailed(_logger, exception.GetType().Name);
            try
            {
                File.Delete(partial);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                WriteFailed(_logger, cleanup.GetType().Name);
            }

            return false;
        }
    }

    /// <summary>關閉列印主機（包含開著列印對話框的瀏覽器）。</summary>
    public void Dispose() => _host.Dispose();

    private nint? Handle() => _owner() is { } window && new WindowInteropHelper(window).Handle is var handle && handle != 0 ? handle : null;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing a PDF failed ({Reason})")]
    private static partial void WriteFailed(ILogger logger, string reason);
}
