using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Search;

/// <summary>
/// 搜尋介面：標題列的搜尋欄、清單上方的說明列與空狀態的動作、資料夾窗格的「已儲存的搜尋」、
/// 搜尋結果在閱讀區的標示，以及「儲存這個搜尋」命令。
/// </summary>
internal sealed class SearchShell : IDisposable
{
    private readonly ILogger<SearchShell> _logger;

    public SearchShell(
        WorkspaceContext workspace,
        IMailboxDirectory directory,
        ThreadListViewModel list,
        ReadingViewModel reading,
        ConfirmationService confirmations,
        ToastService toasts,
        IOverlayPresenter overlays,
        TimeProvider time,
        SynchronizationContext uiContext,
        ILogger<SearchShell> logger,
        IRecipientSuggestions? contacts = null,
        IRecentSearchStore? recents = null,
        ISavedSearchStore? saved = null)
    {
        _logger = logger;
        Bar = new SearchBarViewModel(workspace, directory, list, new SearchSuggestionEngine(contacts, recents, time), recents, uiContext, ReportFailure);
        Status = new SearchStatusViewModel(workspace, list, Bar);
        SavedSearches = new SavedSearchesViewModel(workspace, Bar, saved, confirmations, toasts, overlays, uiContext, ReportFailure);
        Highlighter = new SearchHighlighter(workspace, reading);
    }

    /// <summary>標題列的搜尋欄。</summary>
    public SearchBarViewModel Bar { get; }

    /// <summary>清單上方的說明列與空狀態的動作。</summary>
    public SearchStatusViewModel Status { get; }

    /// <summary>資料夾窗格的「已儲存的搜尋」與「儲存這個搜尋」。</summary>
    public SavedSearchesViewModel SavedSearches { get; }

    /// <summary>搜尋結果在閱讀區的標示。</summary>
    public SearchHighlighter Highlighter { get; }

    /// <summary>綁定命令並讀取導覽與已儲存的搜尋。只呼叫一次。</summary>
    public async Task StartAsync(CommandRegistry registry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registry);
        SavedSearches.BindCommand(registry);
        await Bar.ActivateAsync(cancellationToken);
        await SavedSearches.ActivateAsync(cancellationToken);
    }

    public void Dispose()
    {
        Highlighter.Dispose();
        SavedSearches.Dispose();
        Status.Dispose();
        Bar.Dispose();
    }

    private void ReportFailure(Exception exception) => SearchLog.Failed(_logger, exception);
}

/// <summary>搜尋介面的日誌訊息。不含查詢文字、位址或任何郵件內容。</summary>
internal static partial class SearchLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "A search interface task failed")]
    public static partial void Failed(ILogger logger, Exception exception);
}

/// <summary>把搜尋介面註冊進相依注入容器。</summary>
internal static class SearchInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="SearchShell"/>。收件者歷史、最近的搜尋與已儲存的搜尋不在容器中時（以範例資料啟動）
    /// 沒有聯絡人的建議、不記錄最近的搜尋、不能儲存搜尋，搜尋欄與說明列照常運作。
    /// 容器中必須另有外殼的工作脈絡、導覽、清單、閱讀區、回饋服務、主視窗與介面執行緒的同步內容。
    /// </summary>
    public static IServiceCollection AddSearchInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => new SearchShell(
            provider.GetRequiredService<WorkspaceContext>(),
            provider.GetRequiredService<IMailboxDirectory>(),
            provider.GetRequiredService<ThreadListViewModel>(),
            provider.GetRequiredService<ReadingViewModel>(),
            provider.GetRequiredService<ConfirmationService>(),
            provider.GetRequiredService<ToastService>(),
            provider.GetRequiredService<IOverlayPresenter>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<SynchronizationContext>(),
            provider.GetRequiredService<ILogger<SearchShell>>(),
            provider.GetService<IRecipientSuggestions>(),
            provider.GetService<IRecentSearchStore>(),
            provider.GetService<ISavedSearchStore>()));
        return services;
    }
}
