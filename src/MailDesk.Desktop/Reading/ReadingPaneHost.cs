using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Web;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Reading;

/// <summary>
/// 把閱讀區的 ViewModel 接到承載閱讀頁的網頁區：ViewModel 的變化成為頁面的訊息，
/// 頁面上的動作成為 ViewModel 的方法呼叫。閱讀窗格與獨立閱讀視窗都使用它。
/// </summary>
/// <remarks>
/// <para>
/// 建立時以 <see cref="ReaderHost.Attach"/> 取得閱讀頁；頁面每次就緒（第一次載入、卸載後重新載入，
/// 或渲染程序當掉之後重新載入）都重送 <c>init</c> 與完整的討論串。
/// </para>
/// <para>只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class ReadingPaneHost : IDisposable
{
    private readonly ReadingViewModel _reading;
    private readonly ReaderPage _page;
    private readonly LinkConfirmation _links;
    private readonly Func<string, string> _text;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _closing = new();
    private readonly ThemeService? _theme;
    private ReadingFindViewModel? _find;
    private bool _disposed;

    /// <param name="reading">閱讀區的 ViewModel。</param>
    /// <param name="host">閱讀主機。</param>
    /// <param name="region">
    /// 尚未載入的網頁區。它的 <see cref="WebRegion.Theme"/> 要在這之前設定：閱讀區的配色依它決定，並隨主題改變。
    /// </param>
    /// <param name="links">連結確認；它的對話框顯示在網頁區所在的視窗。</param>
    /// <param name="text">以資源鍵取得已在地化的文字。</param>
    /// <param name="logger">日誌。</param>
    public ReadingPaneHost(
        ReadingViewModel reading,
        ReaderHost host,
        WebRegion region,
        LinkConfirmation links,
        Func<string, string> text,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(region);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(logger);
        _reading = reading;
        _text = text;
        _logger = logger;
        _links = links;
        _page = host.Attach(region, ReaderProtocol.Schema, links);
        _page.Ready += OnReady;
        _page.MessageReceived += OnMessageReceived;
        region.CoreWebView2Initialized += OnBrowserCreated;
        _reading.ThreadShown += OnThreadShown;
        _reading.CardChanged += OnCardChanged;
        _reading.CardRemoved += OnCardRemoved;
        _reading.Cleared += OnCleared;
        _reading.ScrollToCardRequested += OnScrollToCardRequested;

        // 純文字與沒有指定顏色的郵件依閱讀區的配色顯示；沒有提供主題時維持淺色
        _theme = region.Theme;
        if (_theme is not null)
        {
            ApplyColorScheme();
            _theme.Changed += OnThemeChanged;
        }
    }

    /// <summary>承載閱讀頁的那一頁；測試與獨立閱讀視窗可能需要它。</summary>
    public ReaderPage Page => _page;

    /// <summary>
    /// 建立並接上這個閱讀區的信內尋找：它的動作成為頁面的 <c>find</c>、<c>findNext</c>、<c>findPrevious</c>、<c>clearFind</c>，
    /// 頁面的 <c>findResult</c> 交給它，頁面重新載入時通知它。只能呼叫一次；處置這個主機時一併處置它。
    /// 呼叫端另外把它設為閱讀區的 <see cref="ReadingViewModel.FindInThread"/>，尋找命令與搜尋結果的標示才會經由它進行。
    /// </summary>
    /// <param name="announcer">結果的數字以它向朗讀者宣告（通常是尋找列本身）。</param>
    /// <param name="queryValues">由尋找列的文字產生查詢的值（例如再加上簡繁通用的正規化值）；省略時只有原文。</param>
    /// <exception cref="InvalidOperationException">已經建立過。</exception>
    public ReadingFindViewModel AttachFind(IAnnouncer announcer, Func<string, IReadOnlyList<string>>? queryValues = null)
    {
        ArgumentNullException.ThrowIfNull(announcer);
        if (_find is not null)
        {
            throw new InvalidOperationException("Find in conversation is already attached.");
        }

        _find = new ReadingFindViewModel(_reading, announcer, queryValues);
        _find.Requested += OnFindRequested;
        return _find;
    }

    /// <summary>重送 <c>init</c> 與目前的討論串；頁面就緒時與重新載入之後都要呼叫。</summary>
    public void SendFullState()
    {
        if (!_page.IsReady)
        {
            return;
        }

        // 系統關閉視窗動畫時視為要求減少動態效果
        bool reducedMotion = !System.Windows.SystemParameters.ClientAreaAnimation;
        Post(ReaderHostMessages.Init, ReaderProtocol.Init(_text, CultureInfo.CurrentUICulture, reducedMotion));
        SendThread();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _page.Ready -= OnReady;
        _page.MessageReceived -= OnMessageReceived;
        _reading.ThreadShown -= OnThreadShown;
        _reading.CardChanged -= OnCardChanged;
        _reading.CardRemoved -= OnCardRemoved;
        _reading.Cleared -= OnCleared;
        _reading.ScrollToCardRequested -= OnScrollToCardRequested;
        if (_find is not null)
        {
            _find.Requested -= OnFindRequested;
            _find.Dispose();
        }

        if (_theme is not null)
        {
            _theme.Changed -= OnThemeChanged;
        }

        _closing.Cancel();
        _closing.Dispose();
    }

    private void OnBrowserCreated(object? sender, EventArgs e)
    {
        if (_page.Region.CoreWebView2 is { } core)
        {
            core.ProcessFailed += OnProcessFailed;
        }
    }

    /// <summary>
    /// 渲染程序當掉時以新的工作階段重新載入閱讀頁；頁面就緒之後重送完整的狀態。
    /// 瀏覽器程序整個結束時由網頁區重新建立瀏覽器，這裡只記錄。
    /// </summary>
    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        string kind = e.ProcessFailedKind.ToString();
        ReadingPaneLog.RenderProcessFailed(_logger, kind);
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            return;
        }

        // 事件處理常式執行期間瀏覽器被阻塞；重新載入排到處理常式結束之後
        _page.Region.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => _page.Reload());
    }

    private void OnReady(object? sender, EventArgs e)
    {
        SendFullState();

        // 重新載入的頁面沒有任何標示：尋找列關閉，搜尋結果的標示重新套用
        _find?.PageReloaded();
    }

    private void OnFindRequested(object? sender, ReadingFindRequest request)
    {
        switch (request.Kind)
        {
            case ReadingFindRequestKind.Find:
                _page.ActivateFind();
                Post(ReaderHostMessages.Find, ReaderProtocol.Find(request.Generation, request.Values, request.ShowCurrent));
                break;
            case ReadingFindRequestKind.Next:
                Post(ReaderHostMessages.FindNext, null);
                break;
            case ReadingFindRequestKind.Previous:
                Post(ReaderHostMessages.FindPrevious, null);
                break;
            default:
                Post(ReaderHostMessages.ClearFind, null);
                _page.DeactivateFind();
                break;
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e) => ApplyColorScheme();

    /// <summary>以目前生效的主題設定閱讀區的配色；配色改變時閱讀區會重新產生所有框架。</summary>
    private void ApplyColorScheme() => _reading.ColorScheme = _theme!.Variant switch
    {
        ThemeVariant.Dark => ReaderColorScheme.Dark,
        ThemeVariant.HighContrast => ReaderColorScheme.HighContrast,
        _ => ReaderColorScheme.Light,
    };

    private void OnThreadShown(object? sender, EventArgs e) => SendThread();

    private void OnCardChanged(object? sender, ReadingCardEventArgs e)
    {
        if (Card(e.Message) is { } card)
        {
            Post(ReaderHostMessages.UpdateCard, ReaderProtocol.UpdateCard(card));
        }
    }

    private void OnCardRemoved(object? sender, ReadingCardEventArgs e) =>
        Post(ReaderHostMessages.RemoveCard, ReaderProtocol.ForMessage(Identifier(e.Message)));

    private void OnCleared(object? sender, EventArgs e) => Post(ReaderHostMessages.Clear, null);

    private void OnScrollToCardRequested(object? sender, ReadingCardEventArgs e) =>
        Post(ReaderHostMessages.ScrollToCard, ReaderProtocol.ForMessage(Identifier(e.Message)));

    private ReadingCard? Card(MessageId message) =>
        _reading.Items.OfType<ReadingCardItem>().FirstOrDefault(item => item.Card.Message == message)?.Card;

    private static string Identifier(MessageId message) => message.Value.ToString(CultureInfo.InvariantCulture);

    private void SendThread()
    {
        if (_reading.Thread is not { } thread)
        {
            Post(ReaderHostMessages.Clear, null);
            return;
        }

        _page.ShowsJunkMail = _reading.ShowsJunkMail;
        string threadId = thread.Value.ToString(CultureInfo.InvariantCulture);
        Post(ReaderHostMessages.ShowThread, ReaderProtocol.ShowThread(threadId, _reading.HiddenNotice, _reading.Items));
    }

    /// <summary>送出之前先以協定的規則驗證：不合規是主機端的錯誤，頁面會整則拒絕。</summary>
    private void Post(string type, JsonObject? fields)
    {
        if (!_page.IsReady)
        {
            return;
        }

        try
        {
            ReaderProtocol.Validate(type, fields);
        }
        catch (ReaderProtocolException exception)
        {
            ReadingPaneLog.HostMessageInvalid(_logger, type, exception.Message);
            return;
        }

        _page.Post(type, fields);
    }

    private void OnMessageReceived(object? sender, ReaderMessageEventArgs e)
    {
        if (!ReaderPageActions.TryRead(e.Message, out ReaderPageAction? action))
        {
            ReadingPaneLog.PageMessageInvalid(_logger, e.Message.Type);
            return;
        }

        // 瀏覽器的事件處理常式執行期間瀏覽器被阻塞；動作排到處理常式結束之後
        _page.Region.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => _ = HandleAsync(action));
    }

    private async Task HandleAsync(ReaderPageAction action)
    {
        if (_disposed)
        {
            return;
        }

        CancellationToken token = _closing.Token;
        switch (action.Type)
        {
            case ReaderPageMessages.ToggleCard:
                await _reading.SetExpandedAsync(action.Message, action.Expanded, token);
                break;
            case ReaderPageMessages.ExpandGroup:
                await _reading.ExpandGroupAsync(action.GroupId, token);
                break;
            case ReaderPageMessages.ShowHidden:
                await _reading.ShowHiddenAsync(token);
                break;
            case ReaderPageMessages.NoticeAction:
                await _reading.NoticeActionAsync(action.Message, action.NoticeKind, action.NoticeAction, token);
                break;
            case ReaderPageMessages.AttachmentAction:
                await _reading.AttachmentActionAsync(action.Message, action.AttachmentId, action.AttachmentAction, token);
                break;
            case ReaderPageMessages.SaveAllAttachments:
                await _reading.SaveAllAttachmentsAsync(action.Message, token);
                break;
            case ReaderPageMessages.CardFocused:
                _reading.SetFocusedMessage(action.FocusedMessage);
                break;
            case ReaderPageMessages.QuoteToggled:
                _reading.SetQuoteExpanded(action.Message, action.Expanded);
                break;
            case ReaderPageMessages.CardAction:
                await _reading.CardActionAsync(action.Message, action.CardAction, token);
                break;
            case ReaderPageMessages.FindResult:
                _find?.ApplyResult(action.FindResult!);
                break;
            case ReaderPageMessages.InviteAction when action.InviteAction == ReadingInviteAction.OpenLocation:
                // 網址取自閱讀區自己的資料（頁面只告知按了哪一張卡片的地點），一律經連結的確認
                if (_reading.InviteLink(action.Message) is { } link)
                {
                    await _links.HandleAsync(new LinkRequest(link, IsUserInitiated: true, LinkText: null, FromJunkMail: _reading.ShowsJunkMail));
                }

                break;
            case ReaderPageMessages.InviteAction:
                await _reading.InviteActionAsync(action.Message, action.InviteAction, token);
                break;
            case ReaderPageMessages.InviteConflict:
                _reading.ShowInviteConflict(action.Message, action.ConflictIndex);
                break;
            case ReaderPageMessages.InviteCalendar:
                _reading.SetInviteCalendarChoice(action.Message, action.AddToCalendar, action.Calendar);
                break;
            default:
                // detailsToggled 只是告知：詳細標頭的開合只在頁面內
                break;
        }
    }
}
