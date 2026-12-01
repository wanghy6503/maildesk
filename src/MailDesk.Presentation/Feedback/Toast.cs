namespace MailDesk.Presentation.Feedback;

/// <summary>一則短暫通知：一行訊息、最多一個動作，顯示一段時間後自動消失。</summary>
public sealed class Toast
{
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(5);

    public Toast(string message, FeedbackAction? action = null, TimeSpan? duration = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), duration, "A toast must be shown for a positive duration.");
        }

        Message = message;
        Action = action;
        Duration = duration ?? DefaultDuration;
    }

    public string Message { get; }

    public FeedbackAction? Action { get; }

    /// <summary>不暫停時從出現到自動消失的時間。</summary>
    public TimeSpan Duration { get; }
}
