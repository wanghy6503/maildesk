using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Printing;

namespace MailDesk.Presentation.Reading;

/// <summary>列印與另存 PDF 取用閱讀區目前的內容。</summary>
public sealed partial class ReadingViewModel
{
    /// <summary>
    /// 要列印的郵件與它們目前的框架內容：與畫面上相同的消毒、資源政策、遠端內容的放行、台灣繁體顯示與末端引文的展開狀態。
    /// 指定 <paramref name="message"/> 時只取那一封（內文還沒有載入時先載入，卡片不展開）；
    /// 否則取討論串中已展開並載入內文的郵件，依顯示順序。草稿卡片不列印。
    /// </summary>
    /// <returns>沒有顯示討論串時為 <see langword="null"/>；沒有可以列印的郵件時郵件清單是空的。</returns>
    public async Task<PrintableThread?> GetPrintableAsync(MessageId? message, CancellationToken cancellationToken)
    {
        if (_thread is null)
        {
            return null;
        }

        List<ReadingMessageState> states;
        if (message is { } single)
        {
            if (Find(single) is not { } state || !Displayed().Contains(state) || state.Message.IsDraft)
            {
                return new PrintableThread(PrintSubject, []);
            }

            if (state.Phase != BodyPhase.Ready || state.Rendered is null)
            {
                await EnsureBodyAsync(state, cancellationToken);
            }

            states = [state];
        }
        else
        {
            states = [.. Displayed().Where(state => state.Expanded && !state.Message.IsDraft)];
        }

        return new PrintableThread(
            PrintSubject,
            [.. states
                .Where(state => state.Phase == BodyPhase.Ready && state.Rendered is not null)
                .Select(state => new PrintableMessage(state.Message, state.Rendered!) { QuoteCollapsed = state.QuoteCollapsed })]);
    }

    /// <summary>畫面上顯示的主旨；沒有主旨時是空字串，由列印文件寫入「沒有主旨」。</summary>
    private string PrintSubject => HasSubject ? Subject ?? string.Empty : string.Empty;
}
