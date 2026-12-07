using System.Globalization;
using System.Threading.Channels;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.SyncCli;

/// <summary>各命令的實作。輸出是給人看的文字；結束代碼見 <see cref="SyncCliApp"/>。</summary>
internal sealed class SyncCliCommands(IServiceProvider services, TextReader input, TextWriter output, TextWriter error)
{
    private IStorageReader Reader => services.GetRequiredService<IStorageReader>();

    public async Task<int> AccountsAsync(CancellationToken cancellationToken)
    {
        List<AccountRow> accounts = await Reader.ReadAsync(
            (connection, transaction) => connection.Query<AccountRow>(
                "SELECT id, address, enabled AS enabledFlag, uses_labels AS usesLabelsFlag FROM account ORDER BY sort_order, id",
                transaction: transaction).AsList(),
            cancellationToken);
        if (accounts.Count == 0)
        {
            output.WriteLine("No accounts.");
            return SyncCliApp.Succeeded;
        }

        IAccountSettingsStore settingsStore = services.GetRequiredService<IAccountSettingsStore>();
        foreach (AccountRow account in accounts)
        {
            AccountSettingsReadResult settings = await settingsStore.ReadAsync(new AccountId(account.Id), cancellationToken);
            string servers = settings.IsLoaded ? $" imap {Describe(settings.Settings.Incoming)}, smtp {Describe(settings.Settings.Outgoing)}" : string.Empty;
            output.WriteLine(Invariant(
                $"{account.Id} {account.Address} {(account.Enabled ? "enabled" : "disabled")}, {(account.UsesLabels ? "labels" : "folders")}, settings {settings.Status}{servers}"));

            List<CheckpointRow> checkpoints = await Reader.ReadAsync(
                (connection, transaction) => connection.Query<CheckpointRow>(
                    """
                    SELECT f.path, f.role, s.uid_validity AS uidValidity, s.uid_next AS uidNext, s.synced_min_uid AS syncedMinUid,
                           s.highest_mod_seq AS highestModSeq, s.verified_at AS verifiedAt,
                           (SELECT count(*) FROM placement p WHERE p.folder_id = f.id) AS copies
                    FROM folder f JOIN folder_sync s ON s.folder_id = f.id
                    WHERE f.account_id = @Id ORDER BY f.path
                    """,
                    new { account.Id },
                    transaction).AsList(),
                cancellationToken);
            foreach (CheckpointRow checkpoint in checkpoints)
            {
                string verified = checkpoint.VerifiedAt is { } at ? DateTimeOffset.FromUnixTimeMilliseconds(at).ToString("u", CultureInfo.InvariantCulture) : "never";
                output.WriteLine(Invariant(
                    $"  {checkpoint.Path} ({checkpoint.Role ?? "general"}): uidvalidity {checkpoint.UidValidity}, uidnext {checkpoint.UidNext}, synced from {checkpoint.SyncedMinUid}, modseq {checkpoint.HighestModSeq?.ToString(CultureInfo.InvariantCulture) ?? "-"}, verified {verified}, {checkpoint.Copies} copies"));
            }
        }

        return SyncCliApp.Succeeded;
    }

    public async Task<int> ImportClientAsync(SyncCliRequest request, CancellationToken cancellationToken)
    {
        IOAuthClientRegistry registry = services.GetRequiredService<IOAuthClientRegistry>();
        OAuthClientImportResult result;
        if (request.Provider == OAuthProvider.Google)
        {
            string content;
            try
            {
                content = await File.ReadAllTextAsync(request.ClientFile!, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                error.WriteLine($"The client file could not be read ({exception.GetType().Name}).");
                return SyncCliApp.Failed;
            }

            result = await registry.ImportGoogleAsync(content, cancellationToken);
        }
        else
        {
            result = await registry.ImportMicrosoftAsync(request.ClientId!, request.Tenant, cancellationToken);
        }

        if (!result.Succeeded)
        {
            error.WriteLine($"The client was not imported: {result.Problem}.");
            return SyncCliApp.Failed;
        }

        output.WriteLine($"Imported the {request.Provider} client.");
        return SyncCliApp.Succeeded;
    }

    public async Task<int> AddPasswordAsync(SyncCliRequest request, CancellationToken cancellationToken)
    {
        // 密碼只從標準輸入讀取，不出現在命令列與日誌
        string? password = await input.ReadLineAsync(cancellationToken);
        if (string.IsNullOrEmpty(password))
        {
            error.WriteLine("Write the password as the first line of standard input.");
            return SyncCliApp.InvalidArguments;
        }

        if (!ProviderAutofill.TrySuggest(request.Address, out ConnectionSuggestion? suggestion))
        {
            throw new InvalidOperationException("The address was validated when the arguments were parsed.");
        }

        ConnectionSuggestion servers = suggestion with
        {
            Incoming = Edit(suggestion.Incoming, request.ImapHost, request.ImapPort, request.ImapSecurity, request.UserName),
            Outgoing = Edit(suggestion.Outgoing, request.SmtpHost, request.SmtpPort, request.SmtpSecurity, request.UserName),
        };
        var accountRequest = new PasswordAccountRequest(servers, request.DisplayName ?? string.Empty)
        {
            IncomingPinnedCertificate = request.TrustImapCertificate,
            OutgoingPinnedCertificate = request.TrustSmtpCertificate,
        };
        AccountSetupResult result = await services.GetRequiredService<IAccountUseCases>().AddPasswordAccountAsync(accountRequest, password, cancellationToken);
        return Report(result);
    }

    public async Task<int> AddOAuthAsync(SyncCliRequest request, CancellationToken cancellationToken)
    {
        MailProviderDescriptor provider = request.Provider == OAuthProvider.Google ? MailProviders.Google : MailProviders.Microsoft;
        var accountRequest = new OAuthAccountRequest(provider, request.DisplayName ?? string.Empty)
        {
            IncomingPinnedCertificate = request.TrustImapCertificate,
            OutgoingPinnedCertificate = request.TrustSmtpCertificate,
        };
        AccountSetupResult result = await services.GetRequiredService<IAccountUseCases>().AddOAuthAccountAsync(
            accountRequest,
            started => output.WriteLine(started.BrowserOpened
                ? "Sign in in the browser window that was opened; waiting up to 10 minutes."
                : "The browser did not open. Open this address to sign in: " + started.AuthorizationUri.AbsoluteUri),
            cancellationToken);
        return Report(result);
    }

    public async Task<int> SyncAsync(SyncCliRequest request, CancellationToken cancellationToken)
    {
        if (await FindAccountAsync(request.Account!, cancellationToken) is not { } account)
        {
            return SyncCliApp.Failed;
        }

        if (!account.Enabled)
        {
            error.WriteLine($"Account {account.Id} is disabled.");
            return SyncCliApp.Failed;
        }

        MailSyncSupervisor supervisor = services.GetRequiredService<MailSyncSupervisor>();
        var statuses = Channel.CreateUnbounded<AccountSyncStatus>(new UnboundedChannelOptions { SingleReader = true });
        var id = new AccountId(account.Id);
        using IDisposable subscription = supervisor.Subscribe(status =>
        {
            if (status.Account == id)
            {
                statuses.Writer.TryWrite(status);
            }
        });
        await supervisor.StartAccountAsync(id, cancellationToken);
        try
        {
            string? last = null;
            await foreach (AccountSyncStatus status in statuses.Reader.ReadAllAsync(cancellationToken))
            {
                string line = Describe(status);
                if (line != last)
                {
                    output.WriteLine(line);
                    last = line;
                }

                if (!request.UntilIdle)
                {
                    continue;
                }

                if (status.State == AccountSyncState.Synced)
                {
                    if (status.FailingFolders.Count == 0)
                    {
                        return SyncCliApp.Succeeded;
                    }

                    error.WriteLine($"Synced, but these folders are failing: {string.Join(", ", status.FailingFolders.Select(f => f.Value))}.");
                    return SyncCliApp.Failed;
                }

                if (status.State is AccountSyncState.NeedsSetup or AccountSyncState.NeedsReauthorization or AccountSyncState.NeedsAttention or AccountSyncState.Offline or AccountSyncState.RestoreHeld)
                {
                    error.WriteLine(status.Error is { } failure ? $"{status.State}: {failure}" : $"{status.State}");
                    WriteCertificate(status.Error?.Certificate, "imap");
                    return SyncCliApp.Failed;
                }
            }

            return SyncCliApp.Failed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !request.UntilIdle)
        {
            // 沒有 --until-idle 時持續同步，直到按下 Ctrl+C
            return SyncCliApp.Succeeded;
        }
        finally
        {
            await supervisor.StopAsync(CancellationToken.None);
        }
    }

    public async Task<int> VerifyAsync(SyncCliRequest request, CancellationToken cancellationToken)
    {
        if (await FindAccountAsync(request.Account!, cancellationToken) is not { } account)
        {
            return SyncCliApp.Failed;
        }

        var id = new AccountId(account.Id);
        AccountSettingsReadResult settings = await services.GetRequiredService<IAccountSettingsStore>().ReadAsync(id, cancellationToken);
        if (!settings.IsLoaded)
        {
            error.WriteLine($"The settings of account {account.Id} cannot be used ({settings.Status}).");
            return SyncCliApp.Failed;
        }

        IReadOnlyList<SyncDifference> differences;
        try
        {
            // 一條專用的連線，只送出讀取命令；用完登出
            await using ImapSession session = await services.GetRequiredService<ImapConnector>().ConnectAsync(settings.Settings, cancellationToken);
            differences = await new SyncVerifier(Reader).VerifyAsync(id, session, cancellationToken);
        }
        catch (MailErrorException exception)
        {
            error.WriteLine($"The server could not be compared: {exception.Error}");
            WriteCertificate(exception.Error.Certificate, "imap");
            return SyncCliApp.Failed;
        }

        foreach (SyncDifference difference in differences)
        {
            output.WriteLine(Invariant(
                $"{difference.Kind} {difference.FolderPath}{(difference.Uid is { } uid ? $" uid {uid}" : string.Empty)}{(difference.Detail is { } detail ? $" {detail}" : string.Empty)}"));
        }

        output.WriteLine(differences.Count == 0 ? "The database matches the server." : Invariant($"{differences.Count} difference(s)."));
        return differences.Count == 0 ? SyncCliApp.Succeeded : SyncCliApp.Failed;
    }

    public async Task<int> RebuildSearchAsync(CancellationToken cancellationToken)
    {
        // 用寫入者登錄的同一個全文索引重建，文字的萃取與正規化與應用程式完全相同
        SearchIndex index = services.GetServices<ITransactionParticipant>().OfType<SearchIndex>().Single();
        var progress = new RebuildProgressWriter(output);
        await index.RebuildAsync(services.GetRequiredService<IStorageWriter>(), progress, cancellationToken);
        output.WriteLine(Invariant($"Rebuilt the search index of {progress.Processed} messages."));
        return SyncCliApp.Succeeded;
    }

    private static ServerSuggestion Edit(ServerSuggestion server, string? host, int? port, ConnectionSecurity? security, string? userName) => server with
    {
        Host = host ?? server.Host,
        Port = port ?? server.Port,
        Security = security ?? (port is { } chosen ? ProviderAutofill.SuggestSecurity(chosen) ?? server.Security : server.Security),
        UserName = userName ?? server.UserName,
        Authentication = AuthenticationMethod.Password,
    };

    private static string Describe(ServerSettings server) =>
        Invariant($"{server.Host}:{server.Port} {server.Security} {server.Authentication}{(server.PinnedCertificate is null ? string.Empty : " pinned")}");

    private static string Describe(AccountSyncStatus status)
    {
        string text = status.State.ToString();
        if (status.Activity is { } activity)
        {
            text += Invariant($" {activity.Pass} {activity.Kind}{(activity.Folder is { } folder ? $" folder {folder.Value}" : string.Empty)}");
            text += activity.Step is { } step ? $" {step}" : string.Empty;
        }

        if (status.Error is { } failure)
        {
            text += $" {failure}";
        }

        if (status.NextAttemptAt is { } next)
        {
            text += " retry at " + next.ToString("u", CultureInfo.InvariantCulture);
        }

        return text;
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private async Task<AccountRow?> FindAccountAsync(string designation, CancellationToken cancellationToken)
    {
        List<AccountRow> accounts = await Reader.ReadAsync(
            (connection, transaction) => connection.Query<AccountRow>(
                "SELECT id, address, enabled AS enabledFlag, uses_labels AS usesLabelsFlag FROM account ORDER BY id",
                transaction: transaction).AsList(),
            cancellationToken);
        AccountRow? found = long.TryParse(designation, NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            ? accounts.FirstOrDefault(account => account.Id == id)
            : accounts.FirstOrDefault(account => string.Equals(account.Address, designation, StringComparison.OrdinalIgnoreCase));
        if (found is null)
        {
            error.WriteLine($"There is no account '{designation}'; see the accounts command.");
        }

        return found;
    }

    private int Report(AccountSetupResult result)
    {
        switch (result.Outcome)
        {
            case AccountSetupOutcome.Added:
            case AccountSetupOutcome.Reconnected:
                output.WriteLine(Invariant($"{(result.Outcome == AccountSetupOutcome.Added ? "Added" : "Reconnected")} account {result.Account!.Value.Value}."));
                return SyncCliApp.Succeeded;
            case AccountSetupOutcome.SignInCheckFailed:
                error.WriteLine("The sign-in check failed; nothing was saved.");
                WriteServerCheck(result.Check!.Incoming, "imap");
                WriteServerCheck(result.Check.Outgoing, "smtp");
                return SyncCliApp.Failed;
            case AccountSetupOutcome.OAuthClientUnavailable:
                error.WriteLine(result.Error is null
                    ? "Import the OAuth client first (import-client)."
                    : $"The imported OAuth client cannot be used ({result.Error}); import it again.");
                return SyncCliApp.Failed;
            default:
                error.WriteLine($"No account was added: {result.Outcome} {result.OAuthSignIn}");
                return SyncCliApp.Failed;
        }
    }

    private void WriteServerCheck(ServerSignInCheck check, string name)
    {
        error.WriteLine(check.Error is null ? $"  {name}: signed in" : $"  {name}: {check.Error}");
        WriteCertificate(check.UntrustedCertificate, name);
    }

    private void WriteCertificate(ServerCertificateInfo? certificate, string name)
    {
        if (certificate is null)
        {
            return;
        }

        error.WriteLine($"    certificate subject: {certificate.Subject}");
        error.WriteLine($"    issuer: {certificate.Issuer}");
        error.WriteLine(Invariant($"    valid: {certificate.NotBefore:u} to {certificate.NotAfter:u}"));
        error.WriteLine($"    problems: {certificate.Problems}");
        error.WriteLine($"    sha-256: {certificate.Sha256}");
        error.WriteLine($"    After reviewing it, trust it with --trust-{name}-certificate {certificate.Sha256}");
    }

    /// <summary>
    /// 重建進度的輸出：開始時一行總數，之後完成的百分比每增加一才寫一行，大的信箱也不會洗版。
    /// 在重建的執行緒上直接寫出，依序而且不會晚於結束的那一行。
    /// </summary>
    private sealed class RebuildProgressWriter(TextWriter output) : IProgress<SearchRebuildProgress>
    {
        private int _percent = -1;

        public int Processed { get; private set; }

        public void Report(SearchRebuildProgress value)
        {
            Processed = value.Processed;
            if (value.Processed == 0)
            {
                output.WriteLine(Invariant($"Rebuilding the search index of {value.Total} messages."));
                return;
            }

            // 重建期間新增的郵件可能讓已處理數超過開始時的總數
            int percent = value.Total == 0 ? 100 : (int)Math.Min(100, value.Processed * 100L / value.Total);
            if (percent == _percent)
            {
                return;
            }

            _percent = percent;
            output.WriteLine(Invariant($"  {value.Processed}/{value.Total} ({percent}%)"));
        }
    }

    /// <summary>帳號列；SQLite 的布林值是 0 或 1。</summary>
    private sealed record AccountRow(long Id, string Address, long EnabledFlag, long UsesLabelsFlag)
    {
        public bool Enabled => EnabledFlag != 0;

        public bool UsesLabels => UsesLabelsFlag != 0;
    }

    /// <summary>
    /// 資料夾與它的檢查點。以屬性對應而不以建構子：查詢沒有任何列時，SQLite 無法得知計算欄位（副本數）的型別，
    /// 以建構子對應會因型別不符而失敗。
    /// </summary>
    private sealed class CheckpointRow
    {
        public string Path { get; set; } = string.Empty;

        public string? Role { get; set; }

        public long UidValidity { get; set; }

        public long UidNext { get; set; }

        public long SyncedMinUid { get; set; }

        public long? HighestModSeq { get; set; }

        public long? VerifiedAt { get; set; }

        public long Copies { get; set; }
    }
}
