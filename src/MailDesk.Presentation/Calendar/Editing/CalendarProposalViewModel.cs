using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>提議新時間的對話框要顯示的事件：標題與目前的開始與結束（對話框以它們為預設值）。</summary>
/// <param name="Title">事件的標題。</param>
/// <param name="Start">目前的開始。</param>
/// <param name="End">目前的結束（全天是不含的結束日）。</param>
public sealed record CalendarProposalRequest(string Title, CalendarTime Start, CalendarTime End);

/// <summary>顯示提議新時間的對話框：使用者送出時傳回提議，取消時傳回 <see langword="null"/>。只能在介面執行緒上呼叫。</summary>
public interface ICalendarProposalDialog
{
    Task<CalendarProposal?> AskAsync(CalendarProposalRequest request);
}

/// <summary>
/// 提議新時間的對話框：開始與結束（全天的事件只有日期，計時的事件是本機時區的日期與時刻）與一段說明。
/// 送出時檢查時間（日期必須有值、時刻是 24 小時制、結束不早於開始），有問題時說明而不關閉。
/// </summary>
public sealed class CalendarProposalViewModel : ObservableObject
{
    private static readonly string[] TimeFormats = [@"h\:mm", @"hh\:mm"];

    private readonly StringTable _text = CalendarEditingStrings.Table;
    private readonly TimeZoneInfo _zone;
    private readonly TaskCompletionSource<CalendarProposal?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DateTime? _startDate;
    private string _startTime;
    private DateTime? _endDate;
    private string _endTime;
    private string _comment = string.Empty;
    private string? _error;

    /// <param name="request">事件的標題與目前的時間。</param>
    /// <param name="localZone">計時的事件以這個時區顯示與輸入。</param>
    public CalendarProposalViewModel(CalendarProposalRequest request, TimeZoneInfo localZone)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(localZone);
        _zone = localZone;
        IsAllDay = request.Start.Kind == CalendarTimeKind.Date;
        Heading = _text.Format("Proposal.Heading", request.Title.Trim().Length > 0 ? request.Title.Trim() : _text["Proposal.NoTitle"]);
        if (IsAllDay)
        {
            DateOnly first = request.Start.Date!.Value;
            DateOnly last = (request.End.Date ?? first.AddDays(1)).AddDays(-1);
            _startDate = first.ToDateTime(TimeOnly.MinValue);
            _endDate = (last < first ? first : last).ToDateTime(TimeOnly.MinValue);
            _startTime = "09:00";
            _endTime = "10:00";
        }
        else
        {
            DateTime start = Wall(request.Start);
            DateTime end = Wall(request.End);
            _startDate = start.Date;
            _endDate = end.Date;
            _startTime = start.ToString("HH:mm", CultureInfo.InvariantCulture);
            _endTime = end.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        SendCommand = new RelayCommand(Send);
        CancelCommand = new RelayCommand(Cancel);
    }

    /// <summary>送出或取消之後要求關閉對話框。</summary>
    public event EventHandler? CloseRequested;

    /// <summary>使用者的選擇：送出時是提議，取消或關閉時是 <see langword="null"/>。</summary>
    public Task<CalendarProposal?> Completion => _completion.Task;

    public string Title => _text["Proposal.Title"];

    public string Heading { get; }

    public string Help => _text["Proposal.Help"];

    /// <summary>全天的事件：只有日期。</summary>
    public bool IsAllDay { get; }

    public bool IsTimed => !IsAllDay;

    public string StartDateLabel => _text["Field.StartDate"];

    public string StartTimeLabel => _text["Field.StartTime"];

    public string EndDateLabel => _text[IsAllDay ? "Field.EndDay" : "Field.EndDate"];

    public string EndTimeLabel => _text["Field.EndTime"];

    public string TimeHint => _text["Field.TimeHint"];

    public string CommentLabel => _text["Proposal.Comment"];

    public string SendText => _text["Proposal.Send"];

    public string CancelText => _text["Action.Cancel"];

    public DateTime? StartDate
    {
        get => _startDate;
        set => SetProperty(ref _startDate, value);
    }

    public string StartTime
    {
        get => _startTime;
        set => SetProperty(ref _startTime, value ?? string.Empty);
    }

    public DateTime? EndDate
    {
        get => _endDate;
        set => SetProperty(ref _endDate, value);
    }

    public string EndTime
    {
        get => _endTime;
        set => SetProperty(ref _endTime, value ?? string.Empty);
    }

    public string Comment
    {
        get => _comment;
        set => SetProperty(ref _comment, value ?? string.Empty);
    }

    /// <summary>時間的問題；沒有問題時為 <see langword="null"/>。</summary>
    public string? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _error is not null;

    public IRelayCommand SendCommand { get; }

    public IRelayCommand CancelCommand { get; }

    /// <summary>對話框被關閉（例如按下視窗的關閉按鈕）而沒有送出：等同取消。</summary>
    public void Closed() => _completion.TrySetResult(null);

    private void Send()
    {
        if (Proposal(out string? error) is not { } proposal)
        {
            Error = error;
            return;
        }

        Error = null;
        _completion.TrySetResult(proposal);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Cancel()
    {
        _completion.TrySetResult(null);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private CalendarProposal? Proposal(out string? error)
    {
        error = null;
        if (_startDate is not { } startDate || _endDate is not { } endDate)
        {
            error = _text["Time.Error.Date"];
            return null;
        }

        if (IsAllDay)
        {
            if (endDate.Date < startDate.Date)
            {
                error = _text["Time.Error.EndDayBeforeStart"];
                return null;
            }

            return new CalendarProposal(
                CalendarTime.OnDate(DateOnly.FromDateTime(startDate)),
                CalendarTime.OnDate(DateOnly.FromDateTime(endDate).AddDays(1)),
                _comment.Trim());
        }

        if (!TryParseTime(_startTime, out TimeSpan startTime) || !TryParseTime(_endTime, out TimeSpan endTime))
        {
            error = _text["Time.Error.Format"];
            return null;
        }

        DateTimeOffset from = Instant(startDate.Date + startTime);
        DateTimeOffset to = Instant(endDate.Date + endTime);
        if (to <= from)
        {
            error = _text["Time.Error.EndBeforeStart"];
            return null;
        }

        return new CalendarProposal(CalendarTime.At(from), CalendarTime.At(to), _comment.Trim());
    }

    private static bool TryParseTime(string text, out TimeSpan time) =>
        TimeSpan.TryParseExact(text.Trim(), TimeFormats, CultureInfo.InvariantCulture, out time) && time < TimeSpan.FromDays(1);

    /// <summary>本機時區的牆上時間換成確切的時刻：不存在的時刻往後移一小時，重複的取較早的一次。</summary>
    private DateTimeOffset Instant(DateTime wall)
    {
        DateTime local = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        if (_zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        TimeSpan offset = _zone.IsAmbiguousTime(local) ? _zone.GetAmbiguousTimeOffsets(local).Max() : _zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    private DateTime Wall(CalendarTime time) => time switch
    {
        { Instant: { } instant } => TimeZoneInfo.ConvertTime(instant, _zone).DateTime,
        { Floating: { } wall } => wall,
        { Date: { } date } => date.ToDateTime(TimeOnly.MinValue),
        _ => default,
    };
}
