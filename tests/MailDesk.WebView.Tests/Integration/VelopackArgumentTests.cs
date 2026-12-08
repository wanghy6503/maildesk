using MailDesk.Desktop.Installation;
using MailDesk.Presentation.Startup;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 安裝與更新的工具加在命令列上的參數。這些參數通常由封裝框架處理完就結束程序，
/// 但萬一沒有，它們也不能讓啟動參數的解析把應用程式擋下來。
/// 不需要瀏覽器、桌面或前景；放在這個測試專案是因為它參考桌面程式的組件。
/// </summary>
public sealed class VelopackArgumentTests
{
    [Theory]
    [InlineData("--veloapp-install")]
    [InlineData("--veloapp-updated")]
    [InlineData("--veloapp-obsolete")]
    [InlineData("--veloapp-uninstall")]
    [InlineData("--squirrel-install")]
    [InlineData("--squirrel-updated")]
    [InlineData("--squirrel-obsolete")]
    [InlineData("--squirrel-uninstall")]
    public void A_hook_argument_and_its_version_are_removed(string hook)
    {
        Assert.Empty(VelopackArguments.Strip([hook, "1.2.3"]));
        Assert.True(VelopackArguments.IsHook(hook));
    }

    [Theory]
    [InlineData("--veloapp-install")]
    [InlineData("--squirrel-uninstall")]
    public void After_stripping_a_hook_argument_the_startup_parser_accepts_what_is_left(string hook)
    {
        StartupOptionsParseResult parsed = StartupOptionsParser.Parse(VelopackArguments.Strip([hook, "1.2.3", "--unattended"]));

        Assert.True(parsed.IsValid, string.Join("; ", parsed.Errors));
        Assert.True(parsed.Options.Unattended);
    }

    /// <summary>這些參數原本會被當成無法辨識的參數；移除它們正是為了這一點。</summary>
    [Fact]
    public void Without_stripping_the_startup_parser_would_refuse_to_start()
    {
        StartupOptionsParseResult parsed = StartupOptionsParser.Parse(["--veloapp-install", "1.2.3"]);

        Assert.False(parsed.IsValid);
        Assert.Contains(StartupArgumentError.UnknownArgument, parsed.ErrorKinds);
    }

    [Fact]
    public void The_applications_own_arguments_are_kept_in_order()
    {
        string[] stripped = VelopackArguments.Strip(["--profile", @"C:\profile", "--veloapp-updated", "2.0.0", "--background"]);

        Assert.Equal(["--profile", @"C:\profile", "--background"], stripped);
    }

    [Fact]
    public void Nothing_is_removed_from_an_ordinary_command_line()
    {
        string[] args = ["--profile", @"C:\profile", "mailto:someone@example.com"];

        Assert.Equal(args, VelopackArguments.Strip(args));
    }

    /// <summary>後面不是版本號時不吃掉下一個參數，否則會連帶吞掉應用程式自己的選項。</summary>
    [Fact]
    public void An_option_following_a_hook_argument_is_not_swallowed()
    {
        Assert.Equal(["--background"], VelopackArguments.Strip(["--veloapp-install", "--background"]));
    }

    [Fact]
    public void An_argument_that_only_looks_similar_is_left_alone()
    {
        Assert.False(VelopackArguments.IsHook("--veloapp"));
        Assert.False(VelopackArguments.IsHook("--profile"));
        Assert.Equal(["--veloapp-installer"], VelopackArguments.Strip(["--veloapp-installer"]));
    }
}
