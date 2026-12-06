using System.Runtime.Versioning;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.SingleInstance;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Smtp;
using MailDesk.SyncCli;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Integration.Tests.SyncCli;

/// <summary>
/// 命令列診斷對 Dovecot：<c>add-password</c>、<c>sync --until-idle</c>、<c>accounts</c>、<c>verify</c>（一致時結束代碼 0；
/// 其他用戶端製造差異而沒有同步時結束代碼 1 並列出差異）、協定紀錄；參數錯誤時結束代碼 2 並一次列出所有問題；
/// 設定檔正被使用時不執行。命令列在同一個程序中執行，<c>add-oauth</c> 以替身代替瀏覽器登入。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
[SupportedOSPlatform("windows")]
public sealed class SyncCliTests(DovecotFixture fixture) : IDisposable
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly int _previousHeaderLimit = ParserOptions.Default.MaxHeaderLength;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-cli-tests", Guid.NewGuid().ToString("N"));

    private string Profile => Path.Combine(_root, "profile");

    public void Dispose()
    {
        ParserOptions.Default.MaxHeaderLength = _previousHeaderLimit;
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task A_password_account_is_added_synced_listed_and_verified_against_the_server()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(5, firstSeed: 1), _cancellationToken);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();

        CliRun added = await RunAsync(
            account.Password + Environment.NewLine,
            "--profile", Profile, "add-password", account.UserName,
            "--imap-host", fixture.Server.Host, "--imap-port", Port(fixture.Server.Port), "--imap-security", "none",
            "--smtp-host", smtp.Host, "--smtp-port", Port(smtp.Port), "--smtp-security=none",
            "--display-name", "Test");
        Assert.True(added.Exit == SyncCliApp.Succeeded, added.ToString());
        Assert.Contains("Added account 1.", added.Output, StringComparison.Ordinal);
        Assert.Empty(smtp.Messages);

        // 還沒有同步過、沒有任何檢查點時也能列出帳號
        CliRun unsynced = await RunAsync(null, "--profile", Profile, "accounts");
        Assert.True(unsynced.Exit == SyncCliApp.Succeeded, unsynced.ToString());
        Assert.Contains($"1 {account.UserName} enabled, folders, settings Loaded", unsynced.Output, StringComparison.Ordinal);

        CliRun synced = await RunAsync(null, "--profile", Profile, "sync", account.UserName.ToUpperInvariant(), "--until-idle");
        Assert.True(synced.Exit == SyncCliApp.Succeeded, synced.ToString());
        Assert.Contains("Synced", synced.Output, StringComparison.Ordinal);

        CliRun listed = await RunAsync(null, "--profile", Profile, "accounts");
        Assert.True(listed.Exit == SyncCliApp.Succeeded, listed.ToString());
        Assert.Contains($"1 {account.UserName} enabled, folders, settings Loaded", listed.Output, StringComparison.Ordinal);
        Assert.Contains("  INBOX (inbox): ", listed.Output, StringComparison.Ordinal);
        Assert.Contains("synced from 1", listed.Output, StringComparison.Ordinal);
        Assert.Contains("5 copies", listed.Output, StringComparison.Ordinal);

        string protocolLog = Path.Combine(_root, "protocol.log");
        CliRun verified = await RunAsync(null, "--profile", Profile, "--protocol-log", protocolLog, "verify", "1");
        Assert.True(verified.Exit == SyncCliApp.Succeeded, verified.ToString());
        Assert.Contains("The database matches the server.", verified.Output, StringComparison.Ordinal);
        string log = await File.ReadAllTextAsync(protocolLog, _cancellationToken);
        Assert.Contains("LOGOUT", log, StringComparison.Ordinal);
        Assert.DoesNotContain(account.Password, log, StringComparison.Ordinal);

        // 其他用戶端的新信與刪除，沒有同步：verify 列出差異並以結束代碼 1 結束
        await account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(1, firstSeed: 100), _cancellationToken);
        CliRun different = await RunAsync(null, "--profile", Profile, "verify", account.UserName);
        Assert.True(different.Exit == SyncCliApp.Failed, different.ToString());
        Assert.Contains("MissingLocally INBOX uid 6", different.Output, StringComparison.Ordinal);
        Assert.Contains("1 difference(s).", different.Output, StringComparison.Ordinal);

        CliRun caughtUp = await RunAsync(null, "--profile", Profile, "sync", "1", "--until-idle");
        Assert.True(caughtUp.Exit == SyncCliApp.Succeeded, caughtUp.ToString());
        Assert.Equal(SyncCliApp.Succeeded, (await RunAsync(null, "--profile", Profile, "verify", "1")).Exit);
    }

    [Fact]
    public async Task A_failed_sign_in_check_saves_nothing_and_exits_with_one()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();

        CliRun run = await RunAsync(
            "a-wrong-password" + Environment.NewLine,
            "--profile", Profile, "add-password", account.UserName,
            "--imap-host", fixture.Server.Host, "--imap-port", Port(fixture.Server.Port), "--imap-security", "none",
            "--smtp-host", smtp.Host, "--smtp-port", Port(smtp.Port), "--smtp-security", "none");

        Assert.True(run.Exit == SyncCliApp.Failed, run.ToString());
        Assert.Contains("imap: Authentication/CredentialRejected", run.Error, StringComparison.Ordinal);
        Assert.Contains("No accounts.", (await RunAsync(null, "--profile", Profile, "accounts")).Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(ProfileLayout.Resolve(Profile).SecretsDirectory) && Directory.EnumerateFiles(ProfileLayout.Resolve(Profile).SecretsDirectory).Any());
    }

    [Fact]
    public async Task Sync_until_idle_stops_with_one_and_the_reason_when_the_account_cannot_sync()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        CliRun added = await RunAsync(
            account.Password + Environment.NewLine,
            "--profile", Profile, "add-password", account.UserName,
            "--imap-host", fixture.Server.Host, "--imap-port", Port(fixture.Server.Port), "--imap-security", "none",
            "--smtp-host", smtp.Host, "--smtp-port", Port(smtp.Port), "--smtp-security", "none");
        Assert.True(added.Exit == SyncCliApp.Succeeded, added.ToString());

        // 密碼在別處被改掉：保存的密碼不再有效
        ProfileLayout profile = ProfileLayout.Resolve(Profile);
        SecretId secret = SecretId.Parse(Path.GetFileNameWithoutExtension(Assert.Single(Directory.GetFiles(profile.SecretsDirectory))));
        new DpapiSecretStore(profile, NullLogger<DpapiSecretStore>.Instance).Replace(secret, "an-outdated-password");

        CliRun run = await RunAsync(null, "--profile", Profile, "sync", account.UserName, "--until-idle");

        Assert.True(run.Exit == SyncCliApp.Failed, run.ToString());
        Assert.Contains("Offline: Authentication/CredentialRejected", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_arguments_exit_with_two_list_every_problem_and_touch_nothing()
    {
        CliRun missing = await RunAsync(null, "sync");
        Assert.Equal(SyncCliApp.InvalidArguments, missing.Exit);
        Assert.Contains("--profile <directory> is required.", missing.Error, StringComparison.Ordinal);
        Assert.Contains("Expected: sync <account>.", missing.Error, StringComparison.Ordinal);
        Assert.Contains("Usage:", missing.Error, StringComparison.Ordinal);

        CliRun several = await RunAsync(
            null,
            "--profile", Profile, "add-password", "not-an-address", "--imap-port", "99999", "--smtp-security", "tls", "--until-idle", "--verbose");
        Assert.Equal(SyncCliApp.InvalidArguments, several.Exit);
        Assert.Contains("'not-an-address' is not an email address.", several.Error, StringComparison.Ordinal);
        Assert.Contains("--imap-port must be a port number from 1 to 65535.", several.Error, StringComparison.Ordinal);
        Assert.Contains("--smtp-security must be ssl, starttls or none.", several.Error, StringComparison.Ordinal);
        Assert.Contains("--until-idle does not apply to this command.", several.Error, StringComparison.Ordinal);
        Assert.Contains("Unrecognized option '--verbose'.", several.Error, StringComparison.Ordinal);

        Assert.Equal(SyncCliApp.InvalidArguments, (await RunAsync(null, "--profile", Profile, "frobnicate")).Exit);
        Assert.Equal(SyncCliApp.InvalidArguments, (await RunAsync(null, "--profile", Profile, "sync", "1", "--until-idle=yes")).Exit);
        Assert.Equal(SyncCliApp.InvalidArguments, (await RunAsync(null, "--profile", Profile, "import-client", "yahoo", "client.json")).Exit);
        Assert.Equal(SyncCliApp.InvalidArguments, (await RunAsync(null, "--profile", "  ", "accounts")).Exit);
        Assert.False(Directory.Exists(Profile));
    }

    [Fact]
    public async Task The_help_lists_only_the_implemented_commands()
    {
        CliRun help = await RunAsync(null, "--help");

        Assert.Equal(SyncCliApp.Succeeded, help.Exit);
        string[] commands = [.. help.Output.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && char.IsAsciiLetterLower(line[0])).Select(line => line.Split(' ')[0])];
        Assert.Equal(["accounts", "import-client", "import-client", "add-password", "add-oauth", "sync", "verify", "rebuild-search"], commands);
    }

    [Fact]
    public async Task A_profile_in_use_by_another_instance_is_left_untouched()
    {
        using SingleInstanceGuard running = SingleInstanceGuard.Acquire(ProfileLayout.Resolve(Profile).Root);
        Assert.True(running.IsPrimary);

        CliRun run = await RunAsync(null, "--profile", Profile, "accounts");

        Assert.Equal(SyncCliApp.Failed, run.Exit);
        Assert.Contains("is in use", run.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Profile));
    }

    [Fact]
    public async Task An_oauth_account_needs_an_imported_client_and_nothing_is_saved_when_the_sign_in_is_cancelled()
    {
        var authorizer = new CancellingAuthorizer();
        Action<IServiceCollection> configure = services => services.AddSingleton<IOAuthAuthorizer>(authorizer);

        CliRun withoutClient = await RunAsync(null, configure, "--profile", Profile, "add-oauth", "microsoft");
        Assert.Equal(SyncCliApp.Failed, withoutClient.Exit);
        Assert.Contains("Import the OAuth client first", withoutClient.Error, StringComparison.Ordinal);
        Assert.Equal(0, authorizer.SignIns);

        CliRun imported = await RunAsync(null, configure, "--profile", Profile, "import-client", "microsoft", "00000000-0000-4000-8000-0000000000aa", "example.onmicrosoft.com");
        Assert.True(imported.Exit == SyncCliApp.Succeeded, imported.ToString());
        Assert.Equal(SyncCliApp.Failed, (await RunAsync(null, configure, "--profile", Profile, "import-client", "microsoft", "not-a-guid")).Exit);

        CliRun cancelled = await RunAsync(null, configure, "--profile", Profile, "add-oauth", "microsoft", "--display-name", "Someone");
        Assert.Equal(SyncCliApp.Failed, cancelled.Exit);
        Assert.Contains("No account was added: Cancelled", cancelled.Error, StringComparison.Ordinal);
        Assert.Equal(1, authorizer.SignIns);
        Assert.Contains("No accounts.", (await RunAsync(null, configure, "--profile", Profile, "accounts")).Output, StringComparison.Ordinal);
    }

    private static string Port(int port) => port.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private Task<CliRun> RunAsync(string? input, params string[] args) => RunAsync(input, null, args);

    private async Task<CliRun> RunAsync(string? input, Action<IServiceCollection>? configure, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await SyncCliApp.RunAsync(args, new StringReader(input ?? string.Empty), output, error, configure, _cancellationToken);
        SqliteConnection.ClearAllPools();
        return new CliRun(exit, output.ToString(), error.ToString());
    }

    private sealed record CliRun(int Exit, string Output, string Error)
    {
        public override string ToString() => $"exit {Exit}{Environment.NewLine}{Output}{Environment.NewLine}{Error}";
    }

    /// <summary>「使用者在瀏覽器取消」的登入：從不開啟瀏覽器，也不建立任何機密。</summary>
    private sealed class CancellingAuthorizer : IOAuthAuthorizer
    {
        private int _signIns;

        public int SignIns => Volatile.Read(ref _signIns);

        public Task<OAuthSignInResult> SignInAsync(
            OAuthClientRegistration client,
            string? expectedAddress = null,
            Action<OAuthAuthorizationStarted>? authorizationStarted = null,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _signIns);
            return Task.FromResult(OAuthSignInResult.Cancelled());
        }

        public Task<OAuthRevocationResult> RevokeAsync(OAuthClientRegistration client, SecretId refreshToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(OAuthRevocationResult.NotSupported);

        public void ForgetAccessToken(SecretId refreshToken)
        {
        }
    }
}
