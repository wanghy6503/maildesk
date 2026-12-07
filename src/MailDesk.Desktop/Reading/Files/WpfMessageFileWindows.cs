using MailDesk.Core.Conversion;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.ActivityDetails;
using MailDesk.Desktop.Shell;
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.RawMessage;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Files;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Windows;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Reading.Files;

/// <summary>
/// 以獨立閱讀視窗顯示開啟的郵件檔：視窗的組法與討論串的獨立閱讀視窗相同（同一個閱讀頁、瀏覽器政策與連結確認），
/// 但討論串、內文、部分的內容與完整原始內容都取自記憶體中的檔案，所以不讀寫郵件資料庫、也不會因為檔案而連線。
/// 檔案中的寄件者無法驗證，遠端內容的放行只在這個視窗內有效、不寫入設定；郵件不會被標為已讀。
/// 視窗的標頭另有「匯入到本機封存」「另存」「檢視原始內容」。位置與獨立閱讀視窗共用一組；主視窗關閉時一併關閉。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫。</remarks>
internal sealed partial class WpfMessageFileWindows : IMessageFileWindows
{
    private readonly IServiceProvider _services;

    public WpfMessageFileWindows(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <inheritdoc/>
    public void Show(MessageFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var source = new MessageFileReading(file);
        MessageFileRendering rendering = _services.GetRequiredService<IMessageFiles>().RenderingFor(file);
        var window = new StandaloneReaderWindow();
        ReadingViewModel? reading = null;
        window.Attach(
            file.Thread.Id,
            confirmations => reading = new ReadingViewModel(
                _services.GetRequiredService<WorkspaceContext>(),
                _services.GetRequiredService<ThreadListViewModel>(),
                source,
                _services.GetRequiredService<IMailboxDirectory>(),
                source,
                rendering.Renderer,
                source,
                new MessageFileRemoteContent(),
                confirmations,
                _services.GetRequiredService<IAttachmentFiles>(),
                _services.GetRequiredService<TimeProvider>(),
                _services.GetRequiredService<SynchronizationContext>(),
                source,
                file.Thread.Id,
                _services.GetService<IDisplayConversion>(),
                rendering.Text,
                _services.GetService<ITextClipboard>()),
            confirmations => new LinkConfirmation(
                confirmations,
                _services.GetRequiredService<IExternalLinkOpener>(),
                _services.GetRequiredService<ITextClipboard>(),
                _services.GetRequiredService<TrustedLinkDomains>(),
                _services.GetRequiredService<IMailtoComposer>()),

            // 開啟的檔案不是信箱中的郵件：不標為已讀，也沒有等待送出或失敗的變更
            _ => null,
            reading => _services.GetRequiredService<ActivityShell>().CreateStandaloneNotice(reading, CancellationToken.None),
            _services.GetRequiredService<ReaderHost>(),
            _services.GetRequiredService<ThemeService>(),
            _services.GetRequiredService<CommandRegistry>(),
            _services.GetRequiredService<ShortcutService>(),
            ShellStrings.Table["AppName"],
            _services.GetRequiredService<ILoggerFactory>());

        ILogger logger = _services.GetRequiredService<ILogger<WpfMessageFileWindows>>();
        var actions = new MessageFileActions(
            file,
            _services.GetService<ILocalArchive>(),
            _services.GetRequiredService<IAttachmentFiles>(),
            _services.GetRequiredService<IRawMessageWindows>(),
            _services.GetRequiredService<ToastService>(),
            _services.GetService<ITextClipboard>(),
            exception => ActionFailed(logger, exception));
        if (actions.CanImport)
        {
            window.AddAction("messageFile.import", "ArrowImport24", actions.ImportLabel, () => Watch(actions.ImportAsync(), logger));
        }

        window.AddAction("messageFile.saveAs", "Save24", actions.SaveAsLabel, () => Watch(actions.SaveAsAsync(), logger));
        window.AddAction("messageFile.viewRaw", "Code24", actions.ViewRawLabel, actions.ViewRaw);
        Printing.PrintingServiceCollectionExtensions.AttachPrinting(window, reading!, _services);
        Preview.AttachmentPreviewServiceCollectionExtensions.AttachPreview(reading!, _services);

        // 郵件檔的視窗就是獨立閱讀視窗：同樣的版面與大小，所以與它們共用一組位置並一起錯開
        _services.GetRequiredService<SecondaryWindows>().Attach(window, WindowKinds.Reader);
        window.Show();
    }

    private static void Watch(Task work, ILogger logger) => _ = ObserveAsync(work, logger);

    private static async Task ObserveAsync(Task work, ILogger logger)
    {
        try
        {
            await work;
        }
        catch (OperationCanceledException)
        {
            // 視窗已經關閉
        }
#pragma warning disable CA1031 // 動作失敗不得讓應用程式結束；記錄後由使用者重試
        catch (Exception exception)
        {
            ActionFailed(logger, exception);
        }
#pragma warning restore CA1031
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "An action in a message file window failed")]
    private static partial void ActionFailed(ILogger logger, Exception exception);
}
