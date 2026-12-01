using MailDesk.Infrastructure.Logging;
using MailDesk.Infrastructure.Profiles;
using Serilog.Core;

namespace MailDesk.Infrastructure.Tests.Logging;

public sealed class FileLoggingTests : IDisposable
{
    private readonly ProfileLayout _profile = ProfileLayout.Resolve(
        Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N")));

    public FileLoggingTests()
    {
        _profile.EnsureCreated();
    }

    public void Dispose()
    {
        Directory.Delete(_profile.Root, recursive: true);
    }

    [Fact]
    public void Events_are_written_to_a_dated_file_in_the_profile_logs_directory()
    {
        using (Logger logger = FileLogging.Create(_profile))
        {
            logger.Information("Started {Component}", "sync");
        }

        string file = Assert.Single(Directory.GetFiles(_profile.LogsDirectory));
        Assert.Matches(@"^maildesk-\d{8}\.log$", Path.GetFileName(file));
        Assert.Contains("[INF]", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.Contains("Started sync", File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void Secrets_in_the_message_properties_and_exception_never_reach_the_file()
    {
        using (Logger logger = FileLogging.Create(_profile))
        {
            logger.Warning("Refresh failed: refresh_token=1//0gSecretInTemplate");
            logger.Warning("Request {Header} for {Address}", "Authorization: Bearer ya29.SecretInProperty", "yichun.lin@example.com");
            logger.Error(
                new InvalidOperationException("LOGIN rejected, password=SecretInException"),
                "Account {AccountCode} could not sign in",
                7);
        }

        string content = File.ReadAllText(Assert.Single(Directory.GetFiles(_profile.LogsDirectory)));

        Assert.DoesNotContain("SecretInTemplate", content, StringComparison.Ordinal);
        Assert.DoesNotContain("SecretInProperty", content, StringComparison.Ordinal);
        Assert.DoesNotContain("SecretInException", content, StringComparison.Ordinal);
        Assert.DoesNotContain("yichun.lin", content, StringComparison.Ordinal);

        // 遮罩不應連同診斷需要的資訊一起抹掉
        Assert.Contains("Account 7 could not sign in", content, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", content, StringComparison.Ordinal);
        Assert.Contains("***@example.com", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Debug_events_are_not_written()
    {
        using (Logger logger = FileLogging.Create(_profile))
        {
            logger.Debug("verbose detail");
            logger.Information("kept");
        }

        string content = File.ReadAllText(Assert.Single(Directory.GetFiles(_profile.LogsDirectory)));
        Assert.DoesNotContain("verbose detail", content, StringComparison.Ordinal);
        Assert.Contains("kept", content, StringComparison.Ordinal);
    }
}
