using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 寄送的快照是內容檔案區的參照來源：寄送存在時清理不刪除它，寄送刪除之後不再參照而被清理；快照不可回收。
/// </summary>
public sealed class SubmissionContentSourceTests : IDisposable
{
    private readonly SendingFixture _fixture = new();
    private readonly string _contentDirectory = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _fixture.Dispose();
        if (Directory.Exists(_contentDirectory))
        {
            Directory.Delete(_contentDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task A_snapshot_is_kept_while_its_submission_exists_and_cleaned_up_after_the_submission_is_deleted()
    {
        var content = new ContentStore(_contentDirectory, NullLogger<ContentStore>.Instance);
        StoredContent snapshot = await content.WriteAsync("From: me@example.com\r\nSubject: Report\r\n\r\nBody\r\n"u8.ToArray(), Token);
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Content = snapshot.Hash, Size = snapshot.Length });
        IContentReferenceSource[] sources = [new SubmissionContentSource()];
        DateTimeOffset afterWriting = DateTimeOffset.UtcNow.AddMinutes(1);

        // 清理在下一次啟動時進行：新的實例不記得上一次執行寫入過的內容
        var restarted = new ContentStore(_contentDirectory, NullLogger<ContentStore>.Instance);

        Assert.False(sources[0].IsEvictable);
        Assert.Equal(
            [snapshot.Hash.Value],
            await _fixture.Reader.ReadAsync((connection, transaction) => sources[0].ReadReferencedHashes(connection, transaction).ToList(), Token));
        Assert.Equal(0, (await restarted.CleanUpAsync(sources, _fixture.Reader, afterWriting, Token)).DeletedFiles);
        Assert.True(restarted.TryOpenRead(snapshot.Hash, out Stream? kept));
        kept.Dispose();

        await _fixture.Service.ReturnToDraftAsync(sent.Submission, Token);

        Assert.Empty(await _fixture.Reader.ReadAsync((connection, transaction) => sources[0].ReadReferencedHashes(connection, transaction).ToList(), Token));
        Assert.Equal(1, (await restarted.CleanUpAsync(sources, _fixture.Reader, afterWriting, Token)).DeletedFiles);
        Assert.False(restarted.TryOpenRead(snapshot.Hash, out _));
    }
}
