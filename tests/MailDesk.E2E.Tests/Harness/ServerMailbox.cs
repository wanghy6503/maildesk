using System.Diagnostics;
using MailDesk.ProtocolTesting.Imap;
using MailKit;

namespace MailDesk.E2E.Tests.Harness;

/// <summary>
/// 直接以 IMAP 查詢測試伺服器上的結果。應用程式在本機寫入操作之後才由同步執行者送出命令，
/// 所以每個斷言都以有逾時的輪詢等待伺服器到達預期的狀態，不以固定的時間等待。
/// </summary>
internal static class ServerMailbox
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>反覆讀取資料夾直到 <paramref name="condition"/> 成立或逾時；回傳最後一次讀到的狀態與是否成立。</summary>
    public static async Task<(FolderState State, bool Satisfied)> WaitForAsync(
        ImapTestAccount account,
        string folder,
        Func<FolderState, bool> condition,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            FolderState state = await ReadAsync(account, folder, cancellationToken);
            if (condition(state))
            {
                return (state, true);
            }

            if (stopwatch.Elapsed >= timeout)
            {
                return (state, false);
            }

            await Task.Delay(PollInterval, cancellationToken);
        }
    }

    public static async Task<FolderState> ReadAsync(ImapTestAccount account, string folder, CancellationToken cancellationToken)
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, cancellationToken);
        return await seeder.GetFolderStateAsync(folder, cancellationToken);
    }

    /// <summary>資料夾中 Message-ID 是 <paramref name="messageId"/> 的郵件；沒有時為 <see langword="null"/>。</summary>
    public static ServerMessage? Find(FolderState state, string messageId) =>
        state.Messages.FirstOrDefault(message => message.MessageId?.Trim('<', '>') == messageId);

    public static bool Contains(FolderState state, string messageId) => Find(state, messageId) is not null;

    public static bool IsSeen(FolderState state, string messageId) =>
        Find(state, messageId) is { } message && message.Flags.HasFlag(MessageFlags.Seen);

    /// <summary>失敗訊息用：資料夾中每封郵件的 Message-ID 與旗標。</summary>
    public static string Describe(FolderState state) =>
        string.Join(" | ", state.Messages.Select(message => $"{message.MessageId} {message.Flags}"));
}
