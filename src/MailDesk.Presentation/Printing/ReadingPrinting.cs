using System.Globalization;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Printing;

/// <summary>列印或另存 PDF 的結果。</summary>
public enum PrintOutcome
{
    /// <summary>列印對話框已經開啟；之後由使用者在對話框中完成或取消，瀏覽器元件不回報結果。</summary>
    DialogShown,

    /// <summary>PDF 已經寫到使用者選擇的檔案。</summary>
    Saved,

    /// <summary>使用者沒有選擇檔案。</summary>
    Cancelled,

    /// <summary>列印主機無法載入文件、無法開啟對話框或無法寫出 PDF；不留下任何檔案。</summary>
    Failed,
}

/// <summary>
/// 以不顯示的列印主機列印與輸出 PDF，由介面層實作。主機的瀏覽器政策與閱讀頁相同：只能取用列印文件，其他請求一律拒絕，
/// 沒有指令碼、表單、新視窗與下載。只能在介面執行緒上呼叫。
/// </summary>
public interface IReadingPrinter
{
    /// <summary>載入列印文件並開啟瀏覽器元件的列印對話框。對話框開啟後就傳回 <see cref="PrintOutcome.DialogShown"/>。</summary>
    /// <param name="document">完整的列印文件（<see cref="PrintDocument.Build"/> 的結果）。</param>
    /// <param name="cancellationToken">取消載入。</param>
    Task<PrintOutcome> PrintAsync(string document, CancellationToken cancellationToken = default);

    /// <summary>讓使用者選擇 PDF 的位置；取消時為 <see langword="null"/>。</summary>
    /// <param name="suggestedFileName">建議的檔名（含副檔名），已經過淨化。</param>
    string? ChoosePdfFile(string suggestedFileName);

    /// <summary>
    /// 載入列印文件並直接輸出 PDF 到 <paramref name="path"/>：成功時是 <see cref="PrintOutcome.Saved"/>；
    /// 失敗時是 <see cref="PrintOutcome.Failed"/>，而且不留下寫到一半的檔案。
    /// </summary>
    Task<PrintOutcome> SaveAsPdfAsync(string document, string path, CancellationToken cancellationToken = default);
}

/// <summary>
/// 閱讀區的列印與另存 PDF：郵件卡片選單的「列印」（單封）、命令列的「列印討論串」（已展開並載入內文的郵件）、
/// Ctrl+P（有取得焦點的郵件卡片時單封，否則整串）與「另存 PDF」（整串）。列印文件取自閱讀區目前的框架內容，
/// 結果與無法列印的原因以短暫通知說明。
/// </summary>
/// <remarks>所有成員都必須在介面執行緒上呼叫。</remarks>
public sealed class ReadingPrinting
{
    private readonly IReadingPrinter _printer;
    private readonly ToastService _toasts;
    private readonly TimeProvider _time;
    private readonly StringTable _text = PrintStrings.Table;

    /// <param name="printer">列印主機。</param>
    /// <param name="toasts">結果的短暫通知。</param>
    /// <param name="time">日期顯示的時區。</param>
    public ReadingPrinting(IReadingPrinter printer, ToastService toasts, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(time);
        _printer = printer;
        _toasts = toasts;
        _time = time;
    }

    /// <summary>
    /// 把主視窗的列印命令綁到登錄表，作用在 <paramref name="reading"/>（閱讀窗格）。
    /// <paramref name="printing"/> 為 <see langword="null"/> 時（沒有列印主機）命令仍然綁定，執行時說明無法列印。
    /// </summary>
    /// <param name="registry">命令登錄表。</param>
    /// <param name="reading">閱讀窗格。</param>
    /// <param name="printing">列印；沒有時為 <see langword="null"/>。</param>
    /// <param name="showUnavailableReason">說明無法列印。</param>
    /// <param name="onFailure">非預期的失敗。</param>
    public static void Bind(
        CommandRegistry registry,
        ReadingViewModel reading,
        ReadingPrinting? printing,
        Action<string> showUnavailableReason,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        ArgumentNullException.ThrowIfNull(onFailure);

        void Run(Func<ReadingPrinting, Task> work)
        {
            if (printing is null)
            {
                showUnavailableReason(PrintStrings.Table["Unavailable"]);
                return;
            }

            _ = Observe(work(printing), onFailure);
        }

        registry.Bind(CommandIds.ReadingPrintMessage, target =>
        {
            MessageId? message = target?.Items is [MessageTarget { Message: { } id }, ..] ? id : reading.LastMessage;
            Run(print => print.PrintAsync(reading, message, CancellationToken.None));
        });
        registry.Bind(CommandIds.ReadingPrint, _ =>
            Run(print => print.PrintAsync(reading, reading.FocusedMessage, CancellationToken.None)));
        registry.Bind(CommandIds.ReadingPrintThread, _ => Run(print => print.PrintAsync(reading, null, CancellationToken.None)));
        registry.Bind(CommandIds.ReadingSavePdf, _ => Run(print => print.SaveAsPdfAsync(reading, CancellationToken.None)));
    }

    /// <summary>
    /// 開啟列印對話框。指定 <paramref name="message"/> 時只印那一封（內文還沒有載入時先載入），
    /// 否則印討論串中已展開並載入內文的郵件。沒有可以列印的郵件或主機失敗時以短暫通知說明。
    /// </summary>
    public async Task PrintAsync(ReadingViewModel reading, MessageId? message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reading);
        if (await DocumentAsync(reading, message, cancellationToken).ConfigureAwait(true) is not { } document)
        {
            return;
        }

        if (await _printer.PrintAsync(document.Html, cancellationToken).ConfigureAwait(true) == PrintOutcome.Failed)
        {
            _toasts.Show(new Toast(_text["PrintFailed"]));
        }
    }

    /// <summary>
    /// 以討論串中已展開並載入內文的郵件另存 PDF：使用者選擇檔案（預設檔名由主旨產生）之後直接輸出，完成或失敗都以短暫通知說明。
    /// </summary>
    public async Task SaveAsPdfAsync(ReadingViewModel reading, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reading);
        if (await DocumentAsync(reading, null, cancellationToken).ConfigureAwait(true) is not { } document)
        {
            return;
        }

        string name = ExportFileNames.ForSubject(document.Subject, _text["DefaultFileName"]) + ".pdf";
        if (_printer.ChoosePdfFile(name) is not { } path)
        {
            return;
        }

        PrintOutcome outcome = await _printer.SaveAsPdfAsync(document.Html, path, cancellationToken).ConfigureAwait(true);
        _toasts.Show(new Toast(_text[outcome == PrintOutcome.Saved ? "PdfSaved" : "PdfFailed"]));
    }

    private static async Task Observe(Task work, Action<Exception> onFailure)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 討論串已經換掉
        }
#pragma warning disable CA1031 // 命令不得因為背景工作失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            onFailure(exception);
        }
#pragma warning restore CA1031
    }

    private async Task<(string Subject, string Html)?> DocumentAsync(ReadingViewModel reading, MessageId? message, CancellationToken cancellationToken)
    {
        PrintableThread? thread = await reading.GetPrintableAsync(message, cancellationToken).ConfigureAwait(true);
        if (thread is null || thread.Messages.Count == 0)
        {
            _toasts.Show(new Toast(_text["Nothing"]));
            return null;
        }

        return (thread.Subject, PrintDocument.Build(thread, _time.LocalTimeZone, CultureInfo.CurrentUICulture));
    }
}
