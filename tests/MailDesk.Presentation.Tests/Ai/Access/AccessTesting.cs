using MailDesk.Core.Ai.Mcp;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai.Access;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Tests.Ai.Ask;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Access;

/// <summary>記憶體中的 MCP 伺服器控制：記錄套用的設定，狀態與權杖由測試設定。</summary>
internal sealed class FakeMcpServer : IMcpServerControl
{
    public const string Profile = @"C:\Users\Example\AppData\Local\MailDesk";
    public const string Executable = @"C:\Program Files\MailDesk\MailDesk.exe";

    public event EventHandler? StatusChanged;

    public McpServerSettings Settings { get; set; } = McpServerSettings.Default;

    public McpServerStatus Status { get; set; } = new(McpServerState.Stopped, McpServerSettings.DefaultPort, null, 0);

    public List<McpServerSettings> Applied { get; } = [];

    /// <summary>套用之後的狀態；<see langword="null"/> 時依設定為執行中或停止。</summary>
    public McpServerStatus? StatusAfterApply { get; set; }

    /// <summary>為真時套用等到測試放行。</summary>
    public TaskCompletionSource? Gate { get; set; }

    public string? Token { get; set; } = new('a', 64);

    public int TokenReads { get; private set; }

    public int Regenerated { get; private set; }

    public async Task ApplyAsync(McpServerSettings settings, CancellationToken cancellationToken)
    {
        Applied.Add(settings);
        if (Gate is { } gate)
        {
            await gate.Task;
        }

        Settings = settings;
        Status = StatusAfterApply ?? (settings.Enabled
            ? new McpServerStatus(McpServerState.Running, settings.Port, null, 0)
            : new McpServerStatus(McpServerState.Stopped, settings.Port, null, 0));
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public string? GetToken()
    {
        TokenReads++;
        return Token;
    }

    public string RegenerateToken()
    {
        Regenerated++;
        Token = new string((char)('b' + Regenerated - 1), 64);
        return Token;
    }

    public McpClientSetup GetClientSetup() => new(Executable, ["--mcp-stdio", "--profile", Profile]);

    public void Change(McpServerStatus status)
    {
        Status = status;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>記錄寫入的剪貼簿；可以讓它被占用。</summary>
internal sealed class RecordingClipboard : ITextClipboard
{
    public List<string> Texts { get; } = [];

    public bool Busy { get; set; }

    public bool TrySetText(string text)
    {
        if (Busy)
        {
            return false;
        }

        Texts.Add(text);
        return true;
    }
}

/// <summary>授權編輯的服務：兩個帳號（工作帳號有收件匣、垃圾郵件與垃圾桶），加入授權時預設排除垃圾郵件與垃圾桶。</summary>
internal sealed class GrantHarness
{
    public static readonly FolderId Inbox = new(10);
    public static readonly FolderId Junk = new(13);
    public static readonly FolderId Trash = new(14);

    public GrantHarness()
    {
        Directory.Value = new MailboxDirectory(
            [
                new AccountFolders(Mail.WorkAccount,
                [
                    new MailFolder(Inbox, "Inbox", FolderRole.Inbox, false, new FolderCounts(0, 0), []),
                    new MailFolder(Junk, "Junk", FolderRole.Junk, false, new FolderCounts(0, 0), []),
                    new MailFolder(Trash, "Trash", FolderRole.Trash, false, new FolderCounts(0, 0), []),
                ]),
                new AccountFolders(Mail.PersonalAccount, []),
            ],
            new Dictionary<MailboxViewKind, FolderCounts>());
        Grants.Defaults[Mail.Work] = [Junk, Trash];
        Services = new MailboxGrantEditorServices(Grants, Grants, Directory);
    }

    public FakeGrants Grants { get; } = new();

    public FakeDirectory Directory { get; } = new();

    public MailboxGrantEditorServices Services { get; }
}
