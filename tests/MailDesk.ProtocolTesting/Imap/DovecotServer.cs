using System.Net.Sockets;
using System.Text.RegularExpressions;
using Docker.DotNet.Models;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using MailKit.Net.Imap;
using MailKit.Security;

namespace MailDesk.ProtocolTesting.Imap;

/// <summary>
/// 以 Testcontainers 啟動的真實 Dovecot IMAP 伺服器。任何使用者名稱搭配 <see cref="Password"/> 都能登入，
/// 各自得到一個只有特殊用途資料夾的空信箱，因此每個測試用 <see cref="CreateAccount"/> 取得新帳號即可互不干擾。
/// 郵件存放在容器內的 tmpfs，不寫入主機。
/// </summary>
public sealed class DovecotServer : IAsyncDisposable
{
    /// <summary>
    /// 映像檔同時以標籤與摘要釘選：標籤說明版本，摘要保證每次拉到的內容相同。
    /// 設定檔使用 Dovecot 2.4 的語法，升級時必須在新版本的容器中重新驗證。
    /// </summary>
    public const string Image = "dovecot/dovecot:2.4.5@sha256:6b9904b24238f93539a54e409a0b93afe19fe03775844102a17b45a79e2d4ff5";

    /// <summary>所有測試帳號共用的密碼，與伺服器設定中的固定密碼相同。</summary>
    public const string Password = "maildesk-test";

    private const int ContainerImapPort = 31143;
    private const string ConfigResource = "MailDesk.ProtocolTesting.Imap.dovecot.conf";
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(60);

    private readonly IContainer _container;

    private DovecotServer(IContainer container)
    {
        _container = container;
        Host = container.Hostname;
        Port = container.GetMappedPublicPort(ContainerImapPort);
    }

    /// <summary>從測試主機連到 IMAP 服務的主機名稱。</summary>
    public string Host { get; }

    /// <summary>IMAP 服務對應到測試主機的臨時連接埠。</summary>
    public int Port { get; }

    /// <summary>啟動容器並等到可以實際登入為止。Docker 無法使用時擲出 <see cref="InvalidOperationException"/> 並說明原因。</summary>
    public static async Task<DovecotServer> StartAsync(CancellationToken cancellationToken)
    {
        UseUnescapedDockerHostFromJavaProperties();
        IContainer container;
        try
        {
            container = new ContainerBuilder(Image)
                .WithResourceMapping(ReadConfiguration(), FilePath.Of("/etc/dovecot/dovecot.conf"))

                .WithPortBinding(ContainerImapPort, assignRandomHostPort: true)
                .WithCreateParameterModifier(parameters =>
                {
                    parameters.HostConfig ??= new HostConfig();

                    // 映像檔把郵件目錄宣告為 volume；改掛 tmpfs，郵件只存在記憶體中，也不會留下匿名 volume。
                    // tmpfs 預設只有 root 能寫入，而 Dovecot 以 vmail 使用者存取信箱，所以掛載時就開放寫入
                    parameters.HostConfig.Tmpfs = new Dictionary<string, string> { ["/srv/vmail"] = "rw,mode=1777" };

                    // 伺服器以固定密碼接受純文字登入，只對本機開放，不讓區域網路上的其他電腦連入
                    foreach (PortBinding binding in parameters.HostConfig.PortBindings?.Values.SelectMany(b => b) ?? [])
                    {
                        binding.HostIP = "127.0.0.1";
                    }
                })
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("starting up for imap"))
                .Build();
        }
        catch (DockerUnavailableException ex)
        {
            throw DockerUnavailable(ex);
        }

        try
        {
            await container.StartAsync(cancellationToken);
            var server = new DovecotServer(container);
            await server.WaitUntilLoginWorksAsync(cancellationToken);
            return server;
        }
        catch (Exception ex)
        {
            await container.DisposeAsync();
            if (ex is DockerUnavailableException unavailable)
            {
                throw DockerUnavailable(unavailable);
            }

            throw;
        }
    }

    /// <summary>建立一個從未使用過的帳號；第一次登入時伺服器才建立它的信箱。</summary>
    public ImapTestAccount CreateAccount() => new($"user-{Guid.NewGuid():N}@example.com", Password, Host, Port);

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    /// <summary>
    /// Testcontainers for Java 會在使用者目錄的 Testcontainers 設定檔寫入 Docker 端點，並依 Java 的規則跳脫冒號，
    /// 例如 <c>docker.host=npipe\:////./pipe/dockerDesktopLinuxEngine</c>。Testcontainers for .NET 讀取同一個設定檔時
    /// 不處理跳脫，把它當成相對 URI，在尋找 Docker 端點時就擲出例外，整個行程都無法再使用 Testcontainers。
    /// 環境變數 DOCKER_HOST 的優先順序高於設定檔，因此在它尚未設定、而設定檔中的值帶有跳脫字元時，
    /// 把值還原成 .NET 版能接受的寫法後只設定給本行程；使用者的設定檔不做任何修改。
    /// </summary>
    private static void UseUnescapedDockerHostFromJavaProperties()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_HOST")))
        {
            return;
        }

        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".testcontainers.properties");
        if (!File.Exists(path))
        {
            return;
        }

        string? value = File.ReadLines(path)
            .Select(line => Regex.Match(line.Trim(), @"^docker\.host\s*[=:]\s*(?<value>.+)$"))
            .Where(match => match.Success)
            .Select(match => match.Groups["value"].Value)
            .LastOrDefault();
        if (value is null || !value.Contains('\\', StringComparison.Ordinal))
        {
            return;
        }

        string unescaped = Regex.Replace(value, @"\\(.)", "$1");

        // Java 版的具名管道寫成 npipe:////./pipe/名稱，.NET 版只接受 npipe://./pipe/名稱
        const string javaPipePrefix = "npipe:////";
        if (unescaped.StartsWith(javaPipePrefix, StringComparison.Ordinal))
        {
            unescaped = "npipe://" + unescaped[javaPipePrefix.Length..];
        }

        Environment.SetEnvironmentVariable("DOCKER_HOST", unescaped);
    }

    private static byte[] ReadConfiguration()
    {
        using Stream stream = typeof(DovecotServer).Assembly.GetManifestResourceStream(ConfigResource)
            ?? throw new InvalidOperationException($"Embedded resource {ConfigResource} is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static InvalidOperationException DockerUnavailable(Exception inner) =>
        new(
            "Docker is not available, so the IMAP test server cannot be started. "
            + "The protocol integration tests need a running Docker engine with Linux containers; start Docker and run the tests again. "
            + $"Details: {inner.Message}",
            inner);

    /// <summary>
    /// Dovecot 的驗證程序在第一條連線進來時才準備好，日誌出現啟動訊息不代表已能登入；
    /// 實際登入一次成功才算就緒。連線層面的錯誤（連接埠對應尚未生效等）在時限內重試，密碼錯誤等其他錯誤直接失敗。
    /// </summary>
    private async Task WaitUntilLoginWorksAsync(CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + StartupTimeout;
        while (true)
        {
            try
            {
                using var client = new ImapClient { Timeout = 10_000 };
                await client.ConnectAsync(Host, Port, SecureSocketOptions.None, cancellationToken);
                await client.AuthenticateAsync("startup-probe@example.com", Password, cancellationToken);
                await client.DisconnectAsync(true, cancellationToken);
                return;
            }
            catch (Exception ex) when (ex is IOException or SocketException or ImapProtocolException && DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
            }
        }
    }
}
