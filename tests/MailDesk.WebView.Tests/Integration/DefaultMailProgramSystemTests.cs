using System.Diagnostics;
using MailDesk.Core.Integration;
using MailDesk.Desktop.Integration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 預設郵件程式在真實系統上的驗證：寫入這位使用者真正的註冊、開啟系統的預設應用程式設定，最後移除註冊。
/// 會改變這台電腦的設定，只在使用者在場時明確執行；這台電腦已經註冊了 MailDesk 時略過，不取代使用者的註冊。
/// </summary>
public sealed class DefaultMailProgramSystemTests
{
    [Fact(Explicit = true)]
    public void Registering_for_real_lists_MailDesk_in_the_system_default_apps_settings_and_removing_it_cleans_up()
    {
        string executable = Path.ChangeExtension(typeof(DefaultMailProgram).Assembly.Location, ".exe");
        string profile = Path.Combine(Path.GetTempPath(), "MailDesk.SystemTests", Guid.NewGuid().ToString("N"));
        var identity = new AppIdentity(executable, profile, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MailDesk"));
        var program = new DefaultMailProgram(new WindowsUserRegistry(string.Empty), identity, OpenWithShell, NullLogger<DefaultMailProgram>.Instance);
        if (program.GetStatus().State != DefaultMailProgramState.NotRegistered)
        {
            Assert.Skip("MailDesk is already registered on this computer; the test would replace that registration.");
        }

        try
        {
            Assert.True(program.Register());
            DefaultMailProgramStatus registered = program.GetStatus();
            Assert.NotEqual(DefaultMailProgramState.NotRegistered, registered.State);
            Assert.True(registered.IsCurrentProfile);

            // 使用者在場時確認：系統的預設應用程式設定開啟，而且列出 MailDesk
            Assert.True(program.OpenSystemSettings());
        }
        finally
        {
            Assert.True(program.Unregister());
        }

        Assert.Equal(DefaultMailProgramState.NotRegistered, program.GetStatus().State);
    }

    private static bool OpenWithShell(string uri)
    {
        using Process? process = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        return true;
    }
}
