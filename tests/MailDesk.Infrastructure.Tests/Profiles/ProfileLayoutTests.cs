using MailDesk.Infrastructure.Profiles;

namespace MailDesk.Infrastructure.Tests.Profiles;

public sealed class ProfileLayoutTests : IDisposable
{
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_without_requested_root_uses_local_application_data(string? requestedRoot)
    {
        ProfileLayout layout = ProfileLayout.Resolve(requestedRoot);

        string expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MailDesk");
        Assert.Equal(expected, layout.Root);
    }

    [Fact]
    public void Resolve_makes_relative_root_absolute()
    {
        ProfileLayout layout = ProfileLayout.Resolve(Path.Combine("some", "profile"));

        Assert.True(Path.IsPathFullyQualified(layout.Root));
        Assert.Equal(Path.Combine(Environment.CurrentDirectory, "some", "profile"), layout.Root);
    }

    [Fact]
    public void Resolve_normalizes_equivalent_spellings_to_the_same_root()
    {
        string plain = ProfileLayout.Resolve(_scratch).Root;
        string withSeparator = ProfileLayout.Resolve(_scratch + Path.DirectorySeparatorChar).Root;
        string withDotSegments = ProfileLayout.Resolve(Path.Combine(_scratch, "child", "..")).Root;

        Assert.Equal(plain, withSeparator);
        Assert.Equal(plain, withDotSegments);
    }

    [Fact]
    public void Logs_directory_is_inside_the_root()
    {
        ProfileLayout layout = ProfileLayout.Resolve(_scratch);

        Assert.Equal(Path.Combine(_scratch, "logs"), layout.LogsDirectory);
    }

    [Fact]
    public void EnsureCreated_creates_root_and_logs_and_can_run_again()
    {
        ProfileLayout layout = ProfileLayout.Resolve(_scratch);

        layout.EnsureCreated();
        layout.EnsureCreated();

        Assert.True(Directory.Exists(layout.Root));
        Assert.True(Directory.Exists(layout.LogsDirectory));
    }
}
