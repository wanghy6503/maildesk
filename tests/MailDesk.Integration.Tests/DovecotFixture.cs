using MailDesk.Integration.Tests;
using MailDesk.ProtocolTesting.Imap;

[assembly: AssemblyFixture(typeof(DovecotFixture))]

namespace MailDesk.Integration.Tests;

/// <summary>
/// 整個測試執行期間共用一個 Dovecot 容器。測試之間以各自的新帳號隔離，不重新啟動容器。
/// Docker 無法使用時，啟動失敗的訊息會出現在每一個測試的結果中，不會默默略過。
/// </summary>
public sealed class DovecotFixture : IAsyncLifetime
{
    private DovecotServer? _server;

    public DovecotServer Server => _server ?? throw new InvalidOperationException("The IMAP test server has not been started.");

    public ImapTestAccount CreateAccount() => Server.CreateAccount();

    public async ValueTask InitializeAsync() =>
        _server = await DovecotServer.StartAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }
    }
}
