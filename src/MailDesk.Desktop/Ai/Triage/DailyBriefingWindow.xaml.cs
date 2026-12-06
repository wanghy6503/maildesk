using MailDesk.Presentation.Ai.Triage;

namespace MailDesk.Desktop.Ai.Triage;

/// <summary>每日簡報的視窗。關閉時釋放呈現模型（取消進行中的簡報）。</summary>
internal sealed partial class DailyBriefingWindow
{
    private readonly DailyBriefingViewModel _briefing;

    /// <param name="briefing">簡報的呈現模型；視窗關閉時釋放。</param>
    public DailyBriefingWindow(DailyBriefingViewModel briefing)
    {
        ArgumentNullException.ThrowIfNull(briefing);
        _briefing = briefing;
        InitializeComponent();
        DataContext = briefing;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _briefing.CancelCommand.Execute(null);
        _briefing.Dispose();
    }
}
