using System.Windows;
using MailDesk.Desktop.Reading;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Printing;
using MailDesk.Presentation.Reading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Printing;

/// <summary>把列印註冊進相依注入容器，以及為獨立閱讀視窗接上列印。</summary>
public static class PrintingServiceCollectionExtensions
{
    /// <summary>
    /// 註冊主視窗的 <see cref="ReadingPrinting"/>：列印主機建立在主視窗之下，使用閱讀主機的瀏覽器環境。
    /// </summary>
    /// <remarks>容器中必須另有 <see cref="ReaderHost"/>、<see cref="ToastService"/>、<see cref="TimeProvider"/> 與日誌。</remarks>
    public static IServiceCollection AddReadingPrinting(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(provider => new ReadingPrinting(
            new WpfReadingPrinter(
                () => Application.Current?.MainWindow,
                provider.GetRequiredService<ReaderHost>().EnvironmentOptions,
                provider.GetRequiredService<ILogger<WpfReadingPrinter>>()),
            provider.GetRequiredService<ToastService>(),
            provider.GetRequiredService<TimeProvider>()));
        return services;
    }

    /// <summary>
    /// 為獨立閱讀視窗（包含開啟的郵件檔）接上列印：標頭的「列印討論串」與「另存 PDF」，以及列印命令的快捷鍵
    /// （有取得焦點的郵件卡片時單封，否則整串）。列印主機建立在這個視窗之下，視窗關閉時一併關閉。
    /// 在視窗的 <see cref="StandaloneReaderWindow.Attach"/> 之後、顯示之前呼叫。
    /// </summary>
    internal static void AttachPrinting(StandaloneReaderWindow window, ReadingViewModel reading, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(services);
        var printing = new ReadingPrinting(
            WpfReadingPrinter.For(
                window,
                services.GetRequiredService<ReaderHost>().EnvironmentOptions,
                services.GetRequiredService<ILogger<WpfReadingPrinter>>()),
            services.GetRequiredService<ToastService>(),
            services.GetRequiredService<TimeProvider>());
        ILogger logger = services.GetRequiredService<ILogger<WpfReadingPrinter>>();
        CommandRegistry commands = services.GetRequiredService<CommandRegistry>();

        CommandDefinition printThread = commands.Get(CommandIds.ReadingPrintThread);
        CommandDefinition savePdf = commands.Get(CommandIds.ReadingSavePdf);
        window.AddAction(printThread.Id, printThread.Icon, printThread.Title, () => Watch(printing.PrintAsync(reading, null, CancellationToken.None), logger));
        window.AddAction(savePdf.Id, savePdf.Icon, savePdf.Title, () => Watch(printing.SaveAsPdfAsync(reading, CancellationToken.None), logger));
        window.AddShortcut(CommandIds.ReadingPrint, () => Watch(printing.PrintAsync(reading, reading.FocusedMessage, CancellationToken.None), logger));
    }

    private static void Watch(Task work, ILogger logger) => _ = ObserveAsync(work, logger);

    private static async Task ObserveAsync(Task work, ILogger logger)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 視窗已經關閉
        }
#pragma warning disable CA1031 // 列印失敗不得讓應用程式結束；記錄後由使用者重試
        catch (Exception exception)
        {
            PrintingLog.WorkFailed(logger, exception);
        }
#pragma warning restore CA1031
    }
}

/// <summary>列印的日誌訊息。只記錄種類，不記錄內容與路徑。</summary>
internal static partial class PrintingLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Printing from a reader window failed")]
    public static partial void WorkFailed(ILogger logger, Exception exception);
}
