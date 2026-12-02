namespace MailDesk.E2E.Tests.Harness;

public sealed class AppLaunchOptionsTests
{
    private const string Profile = @"C:\temp\maildesk-profile";

    [Fact]
    public void Default_options_pass_the_profile_the_system_theme_and_the_unattended_flag()
    {
        IReadOnlyList<string> arguments = new AppLaunchOptions().BuildArguments(Profile);

        Assert.Equal(["--profile", Profile, "--theme", "system", "--unattended"], arguments);
    }

    [Theory]
    [InlineData(AppTheme.System, "system")]
    [InlineData(AppTheme.Light, "light")]
    [InlineData(AppTheme.Dark, "dark")]
    [InlineData(AppTheme.HighContrast, "highcontrast")]
    public void Theme_is_passed_as_its_lowercase_argument_value(AppTheme theme, string expected)
    {
        IReadOnlyList<string> arguments = new AppLaunchOptions { Theme = theme }.BuildArguments(Profile);

        Assert.Equal(["--profile", Profile, "--theme", expected, "--unattended"], arguments);
    }

    [Fact]
    public void Unspecified_theme_and_attended_launch_omit_their_arguments()
    {
        IReadOnlyList<string> arguments = new AppLaunchOptions { Theme = null, Unattended = false }.BuildArguments(Profile);

        Assert.Equal(["--profile", Profile], arguments);
    }

    [Fact]
    public void Extra_arguments_follow_the_fixed_arguments_in_order()
    {
        IReadOnlyList<string> arguments = new AppLaunchOptions
        {
            Theme = AppTheme.Dark,
            ExtraArguments = ["--first", "value with space"],
        }.BuildArguments(Profile);

        Assert.Equal(["--profile", Profile, "--theme", "dark", "--unattended", "--first", "value with space"], arguments);
    }
}
