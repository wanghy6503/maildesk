using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Tests.Startup;

public sealed class StartupOptionsParserTests
{
    [Fact]
    public void No_arguments_leaves_every_option_unspecified()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse([]);

        Assert.True(result.IsValid);
        Assert.Null(result.Options.ProfileDirectory);
        Assert.Null(result.Options.Theme);
    }

    [Theory]
    [InlineData("--profile", @"C:\data\profile")]
    [InlineData(@"--profile=C:\data\profile")]
    public void Profile_accepts_separate_and_inline_values(params string[] args)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(args);

        Assert.True(result.IsValid);
        Assert.Equal(@"C:\data\profile", result.Options.ProfileDirectory);
    }

    [Fact]
    public void Profile_value_may_contain_an_equals_sign()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse([@"--profile=C:\data\a=b"]);

        Assert.True(result.IsValid);
        Assert.Equal(@"C:\data\a=b", result.Options.ProfileDirectory);
    }

    [Theory]
    [InlineData("system", AppThemeMode.System)]
    [InlineData("light", AppThemeMode.Light)]
    [InlineData("dark", AppThemeMode.Dark)]
    [InlineData("DARK", AppThemeMode.Dark)]
    public void Theme_is_parsed_without_regard_to_case(string value, AppThemeMode expected)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--theme", value]);

        Assert.True(result.IsValid);
        Assert.Equal(expected, result.Options.Theme);
    }

    [Theory]
    [InlineData("sepia")]
    [InlineData("7")]
    public void Theme_rejects_values_outside_the_known_modes(string value)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--theme", value]);

        Assert.False(result.IsValid);
        Assert.Null(result.Options.Theme);
    }

    [Theory]
    [InlineData("--profile")]
    [InlineData("--profile=")]
    [InlineData("--theme")]
    public void Option_without_a_value_is_an_error(string argument)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse([argument]);

        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData("--profil")]
    [InlineData("stray")]
    public void Unknown_argument_is_an_error(string argument)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse([argument]);

        string error = Assert.Single(result.Errors);
        Assert.Contains(argument, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Repeated_option_takes_its_last_value()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--theme=light", "--profile", "first", "--theme", "dark", "--profile=second"]);

        Assert.True(result.IsValid);
        Assert.Equal("second", result.Options.ProfileDirectory);
        Assert.Equal(AppThemeMode.Dark, result.Options.Theme);
    }

    [Fact]
    public void Options_combine_and_all_errors_are_reported()
    {
        StartupOptionsParseResult valid = StartupOptionsParser.Parse(["--theme=dark", "--profile", "p"]);
        StartupOptionsParseResult invalid = StartupOptionsParser.Parse(["--bogus", "--theme=sepia"]);

        Assert.True(valid.IsValid);
        Assert.Equal("p", valid.Options.ProfileDirectory);
        Assert.Equal(AppThemeMode.Dark, valid.Options.Theme);
        Assert.Equal(2, invalid.Errors.Count);
    }
}
