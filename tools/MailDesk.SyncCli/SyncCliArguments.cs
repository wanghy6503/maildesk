using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;

namespace MailDesk.SyncCli;

/// <summary>命令列診斷的命令。</summary>
public enum SyncCliCommand
{
    Help,
    Accounts,
    ImportClient,
    AddPassword,
    AddOAuth,
    Sync,
    Verify,
    RebuildSearch,
}

/// <summary>解析並檢查過的命令列：每個值都已驗證，執行時不會再因參數失敗。</summary>
public sealed record SyncCliRequest
{
    public required SyncCliCommand Command { get; init; }

    /// <summary>設定檔目錄（未正規化）；說明以外的命令一定有。</summary>
    public string? ProfileDirectory { get; init; }

    /// <summary>協定紀錄的檔案；沒有時不記錄。</summary>
    public string? ProtocolLog { get; init; }

    /// <summary><c>sync</c> 與 <c>verify</c> 的帳號：帳號代碼或位址。</summary>
    public string? Account { get; init; }

    /// <summary><c>add-password</c> 的位址。</summary>
    public string? Address { get; init; }

    /// <summary><c>import-client</c> 與 <c>add-oauth</c> 的供應者。</summary>
    public OAuthProvider? Provider { get; init; }

    /// <summary><c>import-client google</c> 的用戶端設定檔路徑。</summary>
    public string? ClientFile { get; init; }

    /// <summary><c>import-client microsoft</c> 的應用程式識別碼。</summary>
    public string? ClientId { get; init; }

    /// <summary><c>import-client microsoft</c> 的租用戶；沒有時為 <see langword="null"/>。</summary>
    public string? Tenant { get; init; }

    public string? DisplayName { get; init; }

    public string? ImapHost { get; init; }

    public int? ImapPort { get; init; }

    public ConnectionSecurity? ImapSecurity { get; init; }

    public string? SmtpHost { get; init; }

    public int? SmtpPort { get; init; }

    public ConnectionSecurity? SmtpSecurity { get; init; }

    /// <summary>收信與寄信共用的使用者名稱；沒有時依供應者描述或位址。</summary>
    public string? UserName { get; init; }

    /// <summary>放行的收信伺服器憑證指紋。</summary>
    public string? TrustImapCertificate { get; init; }

    /// <summary>放行的寄信伺服器憑證指紋。</summary>
    public string? TrustSmtpCertificate { get; init; }

    /// <summary><c>sync --until-idle</c>。</summary>
    public bool UntilIdle { get; init; }
}

/// <summary>
/// 命令列的解析：選項可寫成 <c>--name value</c> 或 <c>--name=value</c>（第一個等號之後都是值），同一個選項出現多次時以最後一次為準；
/// 有值的選項缺少值或值是空白、沒有值的選項帶了值、無法辨識的選項或命令都是錯誤，所有錯誤一次回報。
/// </summary>
public static class SyncCliArguments
{
    public const string Usage =
        """
        Usage: MailDesk.SyncCli --profile <directory> [--protocol-log <file>] <command> [arguments]

        Commands:
          accounts                                   List the accounts, whether they are enabled and usable, and the checkpoint of every synced folder.
          import-client google <client-file>         Import the Google desktop OAuth client file.
          import-client microsoft <client-id> [<tenant>]
                                                     Import the Microsoft application (client) ID.
          add-password <address> [options]           Add an account that signs in with a password read from standard input.
              --display-name <name>  --user-name <name>
              --imap-host <host>  --imap-port <port>  --imap-security ssl|starttls|none
              --smtp-host <host>  --smtp-port <port>  --smtp-security ssl|starttls|none
              --trust-imap-certificate <sha256>  --trust-smtp-certificate <sha256>
          add-oauth google|microsoft [options]       Add an account by signing in with OAuth in the system browser.
              --display-name <name>  --trust-imap-certificate <sha256>  --trust-smtp-certificate <sha256>
          sync <account> [--until-idle]              Sync the account (ID or address); --until-idle stops once nothing is left to sync.
          verify <account>                           Compare every synced folder on the server with the database, read-only.
          rebuild-search                             Clear the full-text search index and rewrite it for every message, showing progress.
                                                     If it is cancelled, MailDesk completes the index in the background on its next start.

        Exit codes: 0 success; 1 failure, including differences found by verify; 2 invalid command or arguments.
        """;

    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "profile", "protocol-log", "display-name", "user-name", "imap-host", "imap-port", "imap-security", "smtp-host", "smtp-port", "smtp-security",
        "trust-imap-certificate", "trust-smtp-certificate",
    };

    private static readonly HashSet<string> FlagOptions = new(StringComparer.Ordinal) { "until-idle", "help" };

    private static readonly string[] GlobalOptions = ["profile", "protocol-log"];

    private static readonly Dictionary<SyncCliCommand, string[]> CommandOptions = new()
    {
        [SyncCliCommand.Help] = [],
        [SyncCliCommand.Accounts] = [],
        [SyncCliCommand.ImportClient] = [],
        [SyncCliCommand.AddPassword] =
        [
            "display-name", "user-name", "imap-host", "imap-port", "imap-security", "smtp-host", "smtp-port", "smtp-security",
            "trust-imap-certificate", "trust-smtp-certificate",
        ],
        [SyncCliCommand.AddOAuth] = ["display-name", "trust-imap-certificate", "trust-smtp-certificate"],
        [SyncCliCommand.Sync] = ["until-idle"],
        [SyncCliCommand.Verify] = [],
        [SyncCliCommand.RebuildSearch] = [],
    };

    private static readonly Dictionary<string, SyncCliCommand> Commands = new(StringComparer.Ordinal)
    {
        ["help"] = SyncCliCommand.Help,
        ["accounts"] = SyncCliCommand.Accounts,
        ["import-client"] = SyncCliCommand.ImportClient,
        ["add-password"] = SyncCliCommand.AddPassword,
        ["add-oauth"] = SyncCliCommand.AddOAuth,
        ["sync"] = SyncCliCommand.Sync,
        ["verify"] = SyncCliCommand.Verify,
        ["rebuild-search"] = SyncCliCommand.RebuildSearch,
    };

    /// <summary>解析命令列。</summary>
    /// <returns>成功時是請求、錯誤是空的；否則請求為 <see langword="null"/>，錯誤列出所有問題。</returns>
    public static (SyncCliRequest? Request, IReadOnlyList<string> Errors) Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var errors = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        var positional = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            string token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(token);
                continue;
            }

            int equals = token.IndexOf('=', StringComparison.Ordinal);
            string name = equals < 0 ? token[2..] : token[2..equals];
            string? inline = equals < 0 ? null : token[(equals + 1)..];
            if (ValueOptions.Contains(name))
            {
                string? value = inline ?? (i + 1 < args.Count ? args[++i] : null);
                if (string.IsNullOrWhiteSpace(value))
                {
                    errors.Add($"--{name} needs a value.");
                }
                else
                {
                    options[name] = value;
                }
            }
            else if (FlagOptions.Contains(name))
            {
                if (inline is not null)
                {
                    errors.Add($"--{name} does not take a value.");
                }

                flags.Add(name);
            }
            else
            {
                errors.Add($"Unrecognized option '{token}'.");
            }
        }

        SyncCliCommand? command = null;
        if (flags.Remove("help"))
        {
            command = SyncCliCommand.Help;
        }
        else if (positional.Count == 0)
        {
            errors.Add("No command was given.");
        }
        else if (Commands.TryGetValue(positional[0], out SyncCliCommand known))
        {
            command = known;
            positional.RemoveAt(0);
        }
        else
        {
            errors.Add($"Unrecognized command '{positional[0]}'.");
        }

        if (command is not { } kind)
        {
            return (null, errors);
        }

        if (kind == SyncCliCommand.Help)
        {
            return errors.Count == 0 ? (new SyncCliRequest { Command = kind }, errors) : (null, errors);
        }

        foreach (string name in options.Keys.Concat(flags).Where(name => !GlobalOptions.Contains(name) && !CommandOptions[kind].Contains(name)))
        {
            errors.Add($"--{name} does not apply to this command.");
        }

        if (!options.ContainsKey("profile"))
        {
            errors.Add("--profile <directory> is required.");
        }

        SyncCliRequest request = Build(kind, positional, options, flags, errors);
        return errors.Count == 0 ? (request, errors) : (null, errors);
    }

    private static SyncCliRequest Build(SyncCliCommand kind, List<string> positional, Dictionary<string, string> options, HashSet<string> flags, List<string> errors)
    {
        var request = new SyncCliRequest
        {
            Command = kind,
            ProfileDirectory = options.GetValueOrDefault("profile"),
            ProtocolLog = options.GetValueOrDefault("protocol-log"),
            DisplayName = options.GetValueOrDefault("display-name"),
            UserName = options.GetValueOrDefault("user-name"),
            ImapHost = options.GetValueOrDefault("imap-host"),
            ImapPort = Port(options, "imap-port", errors),
            ImapSecurity = Security(options, "imap-security", errors),
            SmtpHost = options.GetValueOrDefault("smtp-host"),
            SmtpPort = Port(options, "smtp-port", errors),
            SmtpSecurity = Security(options, "smtp-security", errors),
            TrustImapCertificate = Fingerprint(options, "trust-imap-certificate", errors),
            TrustSmtpCertificate = Fingerprint(options, "trust-smtp-certificate", errors),
            UntilIdle = flags.Contains("until-idle"),
        };

        switch (kind)
        {
            case SyncCliCommand.Accounts:
                Expect(positional, 0, 0, "accounts", errors);
                return request;
            case SyncCliCommand.ImportClient:
                OAuthProvider? provider = positional.Count > 0 ? ProviderNamed(positional[0], errors) : null;
                if (provider == OAuthProvider.Google && Expect(positional, 2, 2, "import-client google <client-file>", errors))
                {
                    return request with { Provider = provider, ClientFile = positional[1] };
                }

                if (provider == OAuthProvider.Microsoft && Expect(positional, 2, 3, "import-client microsoft <client-id> [<tenant>]", errors))
                {
                    return request with { Provider = provider, ClientId = positional[1], Tenant = positional.Count > 2 ? positional[2] : null };
                }

                if (positional.Count == 0)
                {
                    errors.Add("import-client needs a provider: google or microsoft.");
                }

                return request;
            case SyncCliCommand.AddPassword:
                if (Expect(positional, 1, 1, "add-password <address>", errors))
                {
                    if (!ProviderAutofill.TrySuggest(positional[0], out _))
                    {
                        errors.Add($"'{positional[0]}' is not an email address.");
                    }

                    return request with { Address = positional[0] };
                }

                return request;
            case SyncCliCommand.AddOAuth:
                return Expect(positional, 1, 1, "add-oauth google|microsoft", errors)
                    ? request with { Provider = ProviderNamed(positional[0], errors) }
                    : request;
            case SyncCliCommand.Sync:
            case SyncCliCommand.Verify:
                return Expect(positional, 1, 1, kind == SyncCliCommand.Sync ? "sync <account>" : "verify <account>", errors)
                    ? request with { Account = positional[0] }
                    : request;
            case SyncCliCommand.RebuildSearch:
                Expect(positional, 0, 0, "rebuild-search", errors);
                return request;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "The command is not a defined value.");
        }
    }

    private static bool Expect(List<string> positional, int min, int max, string form, List<string> errors)
    {
        if (positional.Count >= min && positional.Count <= max)
        {
            return true;
        }

        errors.Add($"Expected: {form}.");
        return false;
    }

    private static OAuthProvider? ProviderNamed(string name, List<string> errors)
    {
        switch (name)
        {
            case "google":
                return OAuthProvider.Google;
            case "microsoft":
                return OAuthProvider.Microsoft;
            default:
                errors.Add($"Unknown provider '{name}'; use google or microsoft.");
                return null;
        }
    }

    private static int? Port(Dictionary<string, string> options, string name, List<string> errors)
    {
        if (!options.TryGetValue(name, out string? text))
        {
            return null;
        }

        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is >= 1 and <= 65535)
        {
            return port;
        }

        errors.Add($"--{name} must be a port number from 1 to 65535.");
        return null;
    }

    private static ConnectionSecurity? Security(Dictionary<string, string> options, string name, List<string> errors)
    {
        if (!options.TryGetValue(name, out string? text))
        {
            return null;
        }

        switch (text)
        {
            case "ssl":
                return ConnectionSecurity.SslOnConnect;
            case "starttls":
                return ConnectionSecurity.StartTls;
            case "none":
                return ConnectionSecurity.None;
            default:
                errors.Add($"--{name} must be ssl, starttls or none.");
                return null;
        }
    }

    private static string? Fingerprint(Dictionary<string, string> options, string name, List<string> errors)
    {
        if (!options.TryGetValue(name, out string? text))
        {
            return null;
        }

        if (text.Length == 64 && text.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
        {
            return text;
        }

        errors.Add($"--{name} must be the SHA-256 fingerprint shown by the sign-in check (64 lowercase hexadecimal characters).");
        return null;
    }
}
