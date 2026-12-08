using MailDesk.Core.Updates;
using MailDesk.Desktop.Integration;
using MailDesk.Desktop.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 套用更新後重新啟動的參數：以 <c>--profile</c> 使用其他設定檔時，重新啟動的程式要回到同一個設定檔。
/// 只檢查登錄到容器中的更新動作帶著什麼參數，不套用任何更新、不啟動任何程序。
/// 不需要瀏覽器、桌面或前景；放在這個測試專案是因為它參考桌面程式的組件。
/// </summary>
public sealed class UpdateRestartArgumentTests
{
    private const string Executable = @"C:\Users\someone\AppData\Local\MailDesk.App\current\MailDesk.exe";
    private const string DefaultProfile = @"C:\Users\someone\AppData\Local\MailDesk";

    [Fact]
    public void Restarting_after_an_update_returns_to_the_profile_given_with_the_profile_option()
    {
        const string Profile = @"D:\Mail\Work Profile";

        VelopackUpdateBackend backend = Backend(new AppIdentity(Executable, Profile, DefaultProfile));

        Assert.Equal(["--profile", Profile], backend.RestartArguments);
    }

    [Fact]
    public void Restarting_after_an_update_of_the_default_profile_adds_no_arguments()
    {
        VelopackUpdateBackend backend = Backend(new AppIdentity(Executable, DefaultProfile, DefaultProfile));

        Assert.Empty(backend.RestartArguments);
    }

    [Fact]
    public void A_backend_created_without_restart_arguments_restarts_without_arguments()
    {
        Assert.Empty(new VelopackUpdateBackend(feedUrl: null).RestartArguments);
    }

    private static VelopackUpdateBackend Backend(AppIdentity identity)
    {
        using ServiceProvider provider = new ServiceCollection().AddSingleton(identity).AddUpdates().BuildServiceProvider();
        return Assert.IsType<VelopackUpdateBackend>(provider.GetRequiredService<IUpdateBackend>());
    }
}
