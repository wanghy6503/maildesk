using MailDesk.Core.Compose;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Tests.Startup;

/// <summary>
/// 新信、背景啟動、移除註冊、重新啟動與位置參數（<c>mailto:</c> 網址、<c>.eml</c> 檔案）的解析：合法的組合、互斥的規則、
/// 惡意的 <c>mailto:</c> 樣本，以及轉送給既有執行個體時的再解析。
/// </summary>
public sealed class LaunchArgumentParsingTests
{
    public static TheoryData<string[], StartupArgumentError> Rejected => new()
    {
        { ["--compose", "mailto:a@example.com"], StartupArgumentError.ConflictingActions },
        { ["--compose", @"C:\mail\message.eml"], StartupArgumentError.ConflictingActions },
        { ["--unregister", "--compose"], StartupArgumentError.UnregisterWithOtherArguments },
        { ["--unregister", "--sample-data"], StartupArgumentError.UnregisterWithOtherArguments },
        { ["--unregister", "--theme=dark"], StartupArgumentError.UnregisterWithOtherArguments },
        { ["--unregister", "mailto:a@example.com"], StartupArgumentError.UnregisterWithOtherArguments },
        { ["--unregister", "--restart-after", "42"], StartupArgumentError.UnregisterWithOtherArguments },
        { ["mailto:a@example.com", "mailto:b@example.com"], StartupArgumentError.TooManyPositionalArguments },
        { ["mailto:a@example.com", @"C:\mail\message.eml"], StartupArgumentError.TooManyPositionalArguments },
        { [@"C:\mail\message.txt"], StartupArgumentError.UnknownArgument },
        { [@"C:\mail\message.eml.exe"], StartupArgumentError.UnknownArgument },
        { [@"C:\mail\message"], StartupArgumentError.UnknownArgument },
        { ["file:///C:/mail/message.eml"], StartupArgumentError.UnknownArgument },
        { [@"file:C:\mail\message.eml"], StartupArgumentError.UnknownArgument },
        { ["http://example.com/message.eml"], StartupArgumentError.UnknownArgument },
        { ["x-mailto:a@example.com"], StartupArgumentError.UnknownArgument },
        { [""], StartupArgumentError.UnknownArgument },
        { ["-compose"], StartupArgumentError.UnknownArgument },
        { [@"C:\mail\a|b.eml"], StartupArgumentError.InvalidFilePath },
        { [@"C:\mail\a?b.eml"], StartupArgumentError.InvalidFilePath },
        { ["--compose=yes"], StartupArgumentError.UnexpectedValue },
        { ["--background=1"], StartupArgumentError.UnexpectedValue },
        { ["--unregister=all"], StartupArgumentError.UnexpectedValue },
        { ["--restart-after"], StartupArgumentError.MissingValue },
        { ["--restart-after", "abc"], StartupArgumentError.InvalidProcessId },
        { ["--restart-after=0"], StartupArgumentError.InvalidProcessId },
        { ["--restart-after=-5"], StartupArgumentError.InvalidProcessId },
        { ["--restart-after=+5"], StartupArgumentError.InvalidProcessId },
        { ["--restart-after= 5"], StartupArgumentError.InvalidProcessId },
        { ["--restart-after=99999999999"], StartupArgumentError.InvalidProcessId },
    };

    [Fact]
    public void Compose_background_and_restart_after_are_parsed()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--compose", "--background", "--restart-after", "4242", "--profile", @"C:\data\profile"]);

        Assert.True(result.IsValid);
        Assert.True(result.Options.Compose);
        Assert.True(result.Options.Background);
        Assert.Equal(4242, result.Options.RestartAfterProcessId);
        Assert.Equal(@"C:\data\profile", result.Options.ProfileDirectory);
        Assert.Equal(new NewMessageRequest(null), LaunchRequest.From(result.Options));
    }

    [Theory]
    [InlineData("--unregister")]
    [InlineData("--unregister", "--profile", @"C:\data\profile")]
    [InlineData("--profile=C:\\data\\profile", "--unregister", "--unregister")]
    [InlineData("--unattended", "--unregister")]
    public void Unregister_combines_only_with_the_profile_and_unattended(params string[] args)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(args);

        Assert.True(result.IsValid);
        Assert.True(result.Options.Unregister);
    }

    [Theory]
    [MemberData(nameof(Rejected))]
    public void Invalid_combinations_and_values_are_rejected_with_their_kind(string[] args, StartupArgumentError expected)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(args);

        Assert.False(result.IsValid);
        Assert.Contains(expected, result.ErrorKinds);
        Assert.Equal(result.Errors.Count, result.ErrorKinds.Count);
    }

    [Fact]
    public void Every_error_is_reported_at_once()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--compose", "mailto:a@example.com", "notes.txt", "--restart-after=x"]);

        Assert.Equal(
            [StartupArgumentError.TooManyPositionalArguments, StartupArgumentError.InvalidProcessId, StartupArgumentError.ConflictingActions, StartupArgumentError.ArgumentAfterMailtoLink],
            result.ErrorKinds);
    }

    [Fact]
    public void A_stray_positional_argument_reuses_the_unknown_argument_message()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["notes.txt"]);

        Assert.Equal(StartupText.UnknownArgument("notes.txt"), Assert.Single(result.Errors));
    }

    [Theory]
    [InlineData("mailto:a@example.com")]
    [InlineData("MAILTO:a@example.com")]
    [InlineData("MailTo:a@example.com")]
    [InlineData("  mailto:a@example.com  ")]
    public void A_mailto_link_is_recognised_without_regard_to_case(string argument)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse([argument]);

        Assert.True(result.IsValid);
        Assert.Equal(argument.Trim(), result.Options.MailtoUri);
        Assert.Equal("a@example.com", Assert.Single(result.Options.Mailto!.To).Address);
        Assert.Null(result.Options.MessageFile);
    }

    [Fact]
    public void A_mailto_link_keeps_recipients_subject_and_body_and_ignores_attachments_and_the_sender()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(
        [
            "mailto:a@example.com?cc=b@example.org&bcc=c@example.net&subject=Hello%20there&body=Line%201%0ALine%202"
            + "&attach=C:%5CWindows%5Cwin.ini&attachment=file:///C:/secret.txt&from=boss@example.com&x-custom=1",
        ]);

        Assert.True(result.IsValid);
        MailtoMessage message = result.Options.Mailto!;
        Assert.Equal(["a@example.com"], message.To.Select(address => address.Address));
        Assert.Equal(["b@example.org"], message.Cc.Select(address => address.Address));
        Assert.Equal(["c@example.net"], message.Bcc.Select(address => address.Address));
        Assert.Equal("Hello there", message.Subject);
        Assert.Equal(["Line 1", "Line 2"], message.BodyLines);

        // 解析結果只有收件者、主旨與內文：沒有任何地方能帶著附件或寄件者
        Assert.DoesNotContain(message.BodyLines, line => line.Contains("win.ini", StringComparison.OrdinalIgnoreCase));
        Assert.Null(result.Options.MessageFile);
        Assert.Same(message, Assert.IsType<NewMessageRequest>(LaunchRequest.From(result.Options)).Mailto);
    }

    [Fact]
    public void A_mailto_link_with_invalid_percent_encoding_keeps_the_original_text()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["mailto:a@example.com?subject=100%25%zz&body=%E4%B8"]);

        Assert.True(result.IsValid);
        Assert.Equal("100%25%zz", result.Options.Mailto!.Subject);
        Assert.Equal(["%E4%B8"], result.Options.Mailto.BodyLines);
    }

    [Fact]
    public void An_overlong_mailto_link_is_cut_at_the_parser_limit()
    {
        string body = new('x', Mailto.MaxLength * 2);
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["mailto:a@example.com?body=" + body]);

        Assert.True(result.IsValid);
        string parsed = Assert.Single(result.Options.Mailto!.BodyLines);
        Assert.True(parsed.Length < Mailto.MaxLength);
    }

    [Theory]
    [InlineData(@"C:\mail\message.eml")]
    [InlineData(@"C:\mail\MESSAGE.EML")]
    [InlineData(@"\\server\share\message.Eml")]
    public void An_eml_path_is_kept_as_an_absolute_path_and_the_file_need_not_exist(string path)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse([path]);

        Assert.True(result.IsValid);
        Assert.Equal(path, result.Options.MessageFile);
        Assert.Equal(new OpenMessageFileRequest(path), LaunchRequest.From(result.Options));
    }

    [Fact]
    public void A_relative_eml_path_is_resolved_against_the_current_directory()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse([@"inbox\..\message.eml"]);

        Assert.True(result.IsValid);
        Assert.Equal(Path.Combine(Environment.CurrentDirectory, "message.eml"), result.Options.MessageFile);
    }

    [Fact]
    public void Without_an_action_the_request_only_shows_the_main_window()
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(["--background", "--theme=dark"]);

        Assert.Same(LaunchRequest.ShowMainWindow, LaunchRequest.From(result.Options));
    }

    [Theory]
    [InlineData("--compose")]
    [InlineData("mailto:a@example.com?subject=Hi&attach=C:%5Cx")]
    [InlineData(@"relative\message.eml")]
    [InlineData("--background")]
    public void Handed_over_arguments_parse_again_into_the_same_request(string argument)
    {
        StartupOptions first = StartupOptionsParser.Parse(["--profile", @"C:\data\profile", "--theme=dark", argument]).Options;

        IReadOnlyList<string> handedOver = StartupArguments.ForHandOver(first);
        StartupOptionsParseResult again = StartupOptionsParser.Parse(handedOver);

        Assert.True(again.IsValid);
        Assert.Equal(LaunchRequest.From(first).GetType(), LaunchRequest.From(again.Options).GetType());
        Assert.Equal(first.Compose, again.Options.Compose);
        Assert.Equal(first.MailtoUri, again.Options.MailtoUri);
        Assert.Equal(first.Mailto?.Subject, again.Options.Mailto?.Subject);
        Assert.Equal(first.MessageFile, again.Options.MessageFile);
        Assert.DoesNotContain(handedOver, item => item.StartsWith("--background", StringComparison.Ordinal) || item.StartsWith("--theme", StringComparison.Ordinal));
    }

    [Fact]
    public void A_handed_over_file_is_already_absolute()
    {
        StartupOptions first = StartupOptionsParser.Parse([@"relative\message.eml"]).Options;

        string handedOver = Assert.Single(StartupArguments.ForHandOver(first));

        Assert.True(Path.IsPathFullyQualified(handedOver));
    }

    [Fact]
    public void Restart_arguments_keep_the_profile_theme_and_pseudo_locale_and_wait_for_this_process()
    {
        StartupOptions options = StartupOptionsParser.Parse(["--profile", "relative", "--theme=HighContrast", "--pseudo-locale", "--compose", "--sample-data"]).Options;

        IReadOnlyList<string> arguments = StartupArguments.ForRestart(options, @"C:\data\relative", 4242);
        StartupOptionsParseResult again = StartupOptionsParser.Parse(arguments);

        Assert.True(again.IsValid);
        Assert.Equal(@"C:\data\relative", again.Options.ProfileDirectory);
        Assert.Equal(AppThemeMode.HighContrast, again.Options.Theme);
        Assert.True(again.Options.PseudoLocalization);
        Assert.Equal(4242, again.Options.RestartAfterProcessId);
        Assert.False(again.Options.Compose);
        Assert.False(again.Options.SampleData);
    }

    [Fact]
    public void Restart_arguments_leave_out_what_was_not_given()
    {
        IReadOnlyList<string> arguments = StartupArguments.ForRestart(new StartupOptions(), @"C:\Users\someone\AppData\Local\MailDesk", 7);

        Assert.Equal(["--restart-after=7"], arguments);
    }
}
