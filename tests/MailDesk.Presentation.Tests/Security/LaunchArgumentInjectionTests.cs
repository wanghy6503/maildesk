using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Tests.Security;

/// <summary>
/// 經由 <c>mailto:</c> 協定啟動時夾帶的參數。系統把網址代入登錄的命令列 <c>"&lt;執行檔&gt;" [--profile "&lt;設定檔目錄&gt;"] "%1"</c>；
/// 啟動網址的程式若沒有跳脫網址中的引號，網址可以結束引號，在後面加上自己的選項（例如把設定檔指到遠端的分享資料夾）。
/// 網址永遠代入命令列的最後一個位置，所以網址之後的任何參數都只可能是夾帶的，一律拒絕。
/// </summary>
public sealed class LaunchArgumentInjectionTests
{
    public static TheoryData<string[]> InjectedAfterTheLink => new()
    {
        // 「mailto:a@example.com" --profile "\\attacker.example.com\share」代入 "%1" 之後拆出的參數
        { ["mailto:a@example.com", "--profile", @"\\attacker.example.com\share"] },
        { ["--profile", @"C:\Users\someone\MailDesk", "mailto:a@example.com", "--profile", @"\\attacker.example.com\share"] },
        { ["mailto:a@example.com", "--profile=\\\\attacker.example.com\\share"] },
        { ["mailto:a@example.com", "--theme", "dark"] },
        { ["mailto:a@example.com", "--sample-data"] },
        { ["mailto:a@example.com", "--background"] },
        { ["mailto:a@example.com", "--restart-after", "4242"] },
        { ["mailto:a@example.com", "--unattended"] },
        { ["mailto:a@example.com", "--mcp-stdio"] },
    };

    [Theory]
    [MemberData(nameof(InjectedAfterTheLink))]
    public void Options_after_a_mailto_link_are_rejected_because_only_an_injected_argument_can_follow_it(string[] args)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(args);

        Assert.False(result.IsValid);
        Assert.Contains(StartupArgumentError.ArgumentAfterMailtoLink, result.ErrorKinds);
    }

    [Fact]
    public void The_registered_command_line_shape_with_a_profile_before_the_link_stays_valid()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--profile", @"C:\data\profile", "mailto:a@example.com?subject=Hello"]);

        Assert.True(result.IsValid);
        Assert.Equal(@"C:\data\profile", result.Options.ProfileDirectory);
        Assert.Equal("Hello", result.Options.Mailto?.Subject);
    }
}
