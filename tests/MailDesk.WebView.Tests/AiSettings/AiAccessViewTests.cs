using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Mcp;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Ai.Settings;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Access;
using MailDesk.Presentation.Reading.Links;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.AiSettings;

/// <summary>
/// 「助手的信箱存取」「MCP」與「稽核」分頁的檢視在產品的資源下載入並繫結到呈現模型（不顯示任何視窗）：
/// 授權編輯控制項出現在前兩頁；MCP 的權杖預設以遮罩顯示，命令列與設定範例不含權杖；稽核的紀錄列出。
/// </summary>
public sealed class AiAccessViewTests
{
    private const string Token = "4d61696c4465736b4d61696c4465736b4d61696c4465736b4d61696c4465736b";

    [Fact]
    public async Task The_access_pages_load_with_the_product_resources_and_bind_to_their_view_models()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            AiSettingsServices services = Services();
            var grants = new Grants();
            var editing = new MailboxGrantEditorServices(grants, grants, new Directory());
            var audit = new Audit();
            var server = new Server();

            var assistant = new AssistantAccessPageViewModel(services, editing, Context());
            var mcp = new McpSettingsPageViewModel(services, new McpSettingsServices(server, editing, new Clipboard()), Context());
            var log = new AiAuditPageViewModel(services, new AiAuditServices(audit, TimeProvider.System), Context());
            await assistant.LoadAsync();
            await mcp.LoadAsync();
            await log.LoadAsync();

            FrameworkElement assistantView = Show("MailDesk.Desktop.Ai.Access.AssistantAccessPageView", assistant);
            Assert.Single(Descendants(assistantView).OfType<UserControl>(), control => AutomationProperties.GetAutomationId(control) == "MailDesk.MailboxGrant");
            Assert.Contains(Descendants(assistantView).OfType<CheckBox>(), box => AutomationProperties.GetAutomationId(box) == "MailDesk.MailboxGrant.Account");

            FrameworkElement mcpView = Show("MailDesk.Desktop.Ai.Access.McpSettingsPageView", mcp);
            Assert.Single(Descendants(mcpView).OfType<UserControl>(), control => AutomationProperties.GetAutomationId(control) == "MailDesk.MailboxGrant");
            Assert.Equal(mcp.TokenText, Find<TextBox>(mcpView, "MailDesk.AiSettings.Mcp.Token").Text);
            Assert.Equal(mcp.CommandLine, Find<TextBox>(mcpView, "MailDesk.AiSettings.Mcp.CommandLine").Text);
            Assert.Equal(mcp.ConfigJson, Find<TextBox>(mcpView, "MailDesk.AiSettings.Mcp.Config").Text);
            Assert.Equal(mcp.StatusText, Find<TextBlock>(mcpView, "MailDesk.AiSettings.Mcp.Status").Text);
            Assert.All(Descendants(mcpView).OfType<TextBox>(), box => Assert.DoesNotContain(Token, box.Text, StringComparison.Ordinal));
            Assert.All(Descendants(mcpView).OfType<TextBlock>(), text => Assert.DoesNotContain(Token, text.Text, StringComparison.Ordinal));

            mcp.ToggleTokenCommand.Execute(null);
            Layout(mcpView);
            Assert.Equal(Token, Find<TextBox>(mcpView, "MailDesk.AiSettings.Mcp.Token").Text);

            FrameworkElement auditView = Show("MailDesk.Desktop.Ai.Access.AiAuditPageView", log);
            ListBox entries = Find<ListBox>(auditView, "MailDesk.AiSettings.Audit.Entries");
            Assert.Same(Assert.Single(log.Entries), Assert.Single(entries.Items.Cast<object>()));
        });
    }

    private static FrameworkElement Show(string name, object page)
    {
        var view = (FrameworkElement)Activator.CreateInstance(typeof(MailDesk.Desktop.Reading.ReaderHost).Assembly.GetType(name, throwOnError: true)!)!;
        view.DataContext = page;
        Layout(view);
        Assert.Contains(Descendants(view).OfType<TextBlock>(), text => text.Text.Length > 0);
        return view;
    }

    private static AiSettingsServices Services() => new(
        new AiSettingsService(new Settings(), new Secrets(), TimeProvider.System, NullLogger<AiSettingsService>.Instance),
        AiModelCatalog.LoadEmbedded(),
        new NoGateway(),
        TimeProvider.System,
        new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

    private static AiSettingsPageContext Context() => new(() => null, _ => { }, CancellationToken.None);

    private static void Layout(FrameworkElement view)
    {
        view.Measure(new Size(1000, 760));
        view.Arrange(new Rect(0, 0, 1000, 760));
        view.UpdateLayout();
    }

    private static T Find<T>(DependencyObject root, string automationId)
        where T : DependencyObject =>
        Descendants(root).OfType<T>().Single(element => AutomationProperties.GetAutomationId(element) == automationId);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed class Server : IMcpServerControl
    {
        public event EventHandler? StatusChanged
        {
            add { }
            remove { }
        }

        public McpServerSettings Settings => new(true, 2588);

        public McpServerStatus Status => new(McpServerState.Running, 2588, null, 1);

        public Task ApplyAsync(McpServerSettings settings, CancellationToken cancellationToken) => Task.CompletedTask;

        public string? GetToken() => Token;

        public string RegenerateToken() => Token;

        public McpClientSetup GetClientSetup() => new(@"C:\Program Files\MailDesk\MailDesk.exe", ["--mcp-stdio", "--profile", @"C:\Users\Example\AppData\Local\MailDesk"]);
    }

    private sealed class Grants : IMailboxAccessPolicy, IMailboxGrantDefaults
    {
        private MailboxGrant _grant = MailboxGrant.None;

        public MailboxGrant GetGrant(AiClientKind client) => _grant;

        public void SetGrant(AiClientKind client, MailboxGrant grant) => _grant = grant;

        public ValueTask<MailboxAccessResult> CheckThreadsAsync(AiClientKind client, MailboxAccessLevel required, IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<MailboxAccessResult> CheckAccountAsync(AiClientKind client, MailboxAccessLevel required, AccountId account, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<AccountGrant> CreateAccountGrantAsync(AccountId account, CancellationToken cancellationToken) => ValueTask.FromResult(new AccountGrant(account, []));
    }

    private sealed class Directory : IMailboxDirectory
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken) => ValueTask.FromResult(new MailboxDirectory(
            [
                new AccountFolders(
                    new Account(new AccountId(1), "Work", "me@example.com", 1),
                    [new MailFolder(new FolderId(10), "Inbox", FolderRole.Inbox, false, new FolderCounts(0, 0), [])]),
            ],
            new Dictionary<MailboxViewKind, FolderCounts>()));
    }

    private sealed class Audit : IAiAccessAudit
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public Task<AiAccessAuditPage> ReadAsync(AiAccessAuditQuery query, CancellationToken cancellationToken) => Task.FromResult(new AiAccessAuditPage(
            [new AiAccessAuditEntry(1, DateTimeOffset.UtcNow, AiClientKind.Mcp, "session-1", MailboxToolNames.SearchMail, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 2, "query=\"report\"")],
            null));

        public Task<int> ClearAsync(AiClientKind? client, CancellationToken cancellationToken) => Task.FromResult(0);
    }

    private sealed class Clipboard : ITextClipboard
    {
        public bool TrySetText(string text) => true;
    }

    private sealed class Settings : ISettingsStore
    {
        public SettingsRecovery? Recovery => null;

        public T Read<T>(string section, T defaultValue) => defaultValue;

        public void Write<T>(string section, T value)
        {
        }
    }

    private sealed class Secrets : ISecretStore
    {
        public SecretId Create(string value) => SecretId.New();

        public SecretReadResult Read(SecretId id) => SecretMissing.Instance;

        public void Replace(SecretId id, string value)
        {
        }

        public void Delete(SecretId id)
        {
        }
    }

    private sealed class NoGateway : IAiGateway
    {
        public Task<IAiTask> StartTaskAsync(AiTaskDefinition definition, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IAiCallSession> OpenSessionAsync(AiSessionOptions options, CancellationToken cancellationToken) => throw new NotSupportedException();

        public AiEndpointDescription? DescribeEndpoint(AiAction action, AiModelProfileId? model = null) => null;

        public Task<IReadOnlyList<AiCachedResult?>> FindCachedResultsAsync(IReadOnlyList<AiResultLookup> lookups, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> ClearCacheAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AiModelListResult> ListModelsAsync(AiProviderId provider, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AiConnectionTestResult> TestConnectionAsync(AiModelProfileId model, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AiUsageOverview> GetUsageAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
