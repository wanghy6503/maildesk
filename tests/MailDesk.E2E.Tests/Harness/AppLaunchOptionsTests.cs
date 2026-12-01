namespace MailDesk.E2E.Tests.Harness;

public sealed class AppLaunchOptionsTests
{
    private const string Profile = @"C:\temp\maildesk-profile";

    [Fact]
    public void Default_options_pass_the_profile_and_the_system_theme()
    {
        IReadOnlyList<string> arguments = new AppLaunchOptions().BuildArguments(Profile);

        Assert.Equal(["--profile", Profile, "--theme", "system"], arguments);
    }

    [Theory]
    [InlineData(AppTheme.System, "system")]
    [InlineData(AppTheme.Light, "light")]
    [InlineData(AppTheme.Dark, "dark")]
    public void Theme_is_passed_as_its_lowercase_argument_value(AppTheme theme, string expected)
    {
        IReadOnlyList<string> arguments = new AppLaunchOptions { Theme = theme }.BuildArguments(Profile);

        Assert.Equal(["--profile", Profile, "--theme", expected], arguments);
    }

    [Fact]
    public void Extra_arguments_follow_the_fixed_arguments_in_order()
    {
        IReadOnlyList<string> arguments = new AppLaunchOptions
        {
            Theme = AppTheme.Dark,
            ExtraArguments = ["--first", "value with space"],
        }.BuildArguments(Profile);

        Assert.Equal(["--profile", Profile, "--theme", "dark", "--first", "value with space"], arguments);
    }
}
