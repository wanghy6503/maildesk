using System.Diagnostics.CodeAnalysis;

namespace MailDesk.Presentation.Commands;

/// <summary>命令此刻能否執行。不可用時一定附帶給使用者看的在地化原因。</summary>
public sealed record CommandAvailability
{
    private CommandAvailability(string? reason) => Reason = reason;

    public static CommandAvailability Available { get; } = new((string?)null);

    [MemberNotNullWhen(false, nameof(Reason))]
    public bool IsAvailable => Reason is null;

    public string? Reason { get; }

    public static CommandAvailability Unavailable(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new CommandAvailability(reason);
    }
}
