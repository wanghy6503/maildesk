using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>這個資料夾內 IMAP 測試共用的小工具：啟動代理、準備郵件、讀取伺服器狀態。</summary>
internal static class ImapTestSupport
{
    public static FaultProxy StartProxy(this DovecotFixture fixture) =>
        FaultProxy.Start(fixture.Server.Host, fixture.Server.Port, ProxyProtocol.Imap);

    /// <summary>不經過代理附加郵件，回傳伺服器指派的 UID。</summary>
    public static async Task<IReadOnlyList<UniqueId>> SeedAsync(
        this ImapTestAccount account,
        string folderPath,
        IEnumerable<TestMessage> messages,
        CancellationToken cancellationToken)
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, cancellationToken);
        return await seeder.AppendAsync(folderPath, messages, cancellationToken);
    }

    /// <summary>附加 <paramref name="count"/> 封預設郵件，種子從 1 起算，Message-ID 為 <c>seed-N@example.com</c>。</summary>
    public static Task<IReadOnlyList<UniqueId>> SeedAsync(this ImapTestAccount account, string folderPath, int count, CancellationToken cancellationToken) =>
        account.SeedAsync(folderPath, TestMessageBuilder.CreateMany(count), cancellationToken);

    /// <summary>不經過代理讀取資料夾目前的狀態。</summary>
    public static async Task<FolderState> StateAsync(this ImapTestAccount account, string folderPath, CancellationToken cancellationToken)
    {
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, cancellationToken);
        return await seeder.GetFolderStateAsync(folderPath, cancellationToken);
    }

    public static string?[] MessageIds(this FolderState state) => [.. state.Messages.Select(m => m.MessageId)];

    /// <summary>用戶端在登入之後送出的命令（不含登入命令本身）。</summary>
    public static IReadOnlyList<string> CommandsAfterLogin(this ProxyTranscript transcript, int connectionId) =>
        [.. transcript.ClientCommands(connectionId).SkipWhile(c => !c.StartsWith("AUTHENTICATE", StringComparison.Ordinal) && !c.StartsWith("LOGIN", StringComparison.Ordinal)).Skip(1)];
}
