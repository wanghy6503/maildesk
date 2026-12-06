using System.Globalization;
using MailDesk.Presentation.Localization;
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
        Assert.False(result.Options.SampleData);
        Assert.False(result.Options.PseudoLocalization);
        Assert.False(result.Options.Unattended);
        Assert.False(result.Options.McpStdio);
    }

    [Fact]
    public void Flags_are_set_by_their_name_alone()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--sample-data", "--pseudo-locale", "--unattended"]);

        Assert.True(result.IsValid);
        Assert.True(result.Options.SampleData);
        Assert.True(result.Options.PseudoLocalization);
        Assert.True(result.Options.Unattended);
    }

    [Theory]
    [InlineData("--sample-data=")]
    [InlineData("--sample-data=yes")]
    [InlineData("--pseudo-locale=true")]
    [InlineData("--unattended=1")]
    [InlineData("--mcp-stdio=on")]
    public void Flag_with_an_inline_value_is_an_error(string argument)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse([argument]);

        string error = Assert.Single(result.Errors);
        Assert.Contains(argument[..argument.IndexOf('=', StringComparison.Ordinal)], error, StringComparison.Ordinal);
        Assert.False(result.Options.SampleData);
        Assert.False(result.Options.PseudoLocalization);
        Assert.False(result.Options.Unattended);
    }

    [Fact]
    public void Flag_does_not_consume_the_next_argument_so_a_separate_value_is_an_unknown_argument()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--sample-data", "yes"]);

        Assert.True(result.Options.SampleData);
        string error = Assert.Single(result.Errors);
        Assert.Contains("yes", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Repeated_flag_is_accepted()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--sample-data", "--theme=dark", "--sample-data"]);

        Assert.True(result.IsValid);
        Assert.True(result.Options.SampleData);
    }

    [Fact]
    public void Mcp_stdio_is_a_flag_that_combines_with_the_profile()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--mcp-stdio", "--profile", @"C:\data\profile"]);

        Assert.True(result.IsValid);
        Assert.True(result.Options.McpStdio);
        Assert.Equal(@"C:\data\profile", result.Options.ProfileDirectory);
        Assert.False(result.Options.Unattended);
    }

    [Theory]
    [InlineData("--unattended")]
    [InlineData("--unattended=1")]
    [InlineData("--mcp-stdio")]
    [InlineData("--mcp-stdio=1")]
    public void Unattended_is_recognised_before_parsing_even_when_the_arguments_are_invalid(string flag)
    {
        string[] args = ["--bogus", flag, "--theme=sepia"];

        Assert.True(StartupOptionsParser.IsUnattended(args));
        Assert.False(StartupOptionsParser.Parse(args).IsValid);
    }

    [Theory]
    [InlineData("--unattendedx")]
    [InlineData("--Unattended")]
    [InlineData("unattended")]
    public void Unattended_requires_its_exact_name(string argument)
    {
        Assert.False(StartupOptionsParser.IsUnattended(["--profile", "p", argument]));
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
    [InlineData("highcontrast", AppThemeMode.HighContrast)]
    [InlineData("HighContrast", AppThemeMode.HighContrast)]
    public void Theme_is_parsed_without_regard_to_case(string value, AppThemeMode expected)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--theme", value]);

        Assert.True(result.IsValid);
        Assert.Equal(expected, result.Options.Theme);
    }

    [Theory]
    [InlineData("sepia")]
    [InlineData("7")]
    [InlineData("1")]
    [InlineData("high-contrast")]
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
        StartupOptionsParseResult valid = StartupOptionsParser.Parse(["--theme=dark", "--sample-data", "--profile", "p", "--unattended"]);
        StartupOptionsParseResult invalid = StartupOptionsParser.Parse(["--bogus", "--theme=sepia", "--sample-data=1", "--profile"]);

        Assert.True(valid.IsValid);
        Assert.Equal("p", valid.Options.ProfileDirectory);
        Assert.Equal(AppThemeMode.Dark, valid.Options.Theme);
        Assert.True(valid.Options.SampleData);
        Assert.True(valid.Options.Unattended);
        Assert.Equal(4, invalid.Errors.Count);
    }

    [Fact]
    public void Error_messages_follow_the_interface_culture()
    {
        CultureInfo original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = InterfaceCulture.English;
            string english = Assert.Single(StartupOptionsParser.Parse(["--bogus"]).Errors);
            CultureInfo.CurrentUICulture = InterfaceCulture.TraditionalChinese;
            string chinese = Assert.Single(StartupOptionsParser.Parse(["--bogus"]).Errors);

            Assert.Equal("Unrecognized argument: --bogus", english);
            Assert.NotEqual(english, chinese);
            Assert.Contains("--bogus", chinese, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }
}
