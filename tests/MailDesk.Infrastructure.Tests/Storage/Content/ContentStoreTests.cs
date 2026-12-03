using System.Security.Cryptography;
using System.Text;
using MailDesk.Infrastructure.Storage.Content;

namespace MailDesk.Infrastructure.Tests.Storage.Content;

public sealed class ContentStoreTests : IDisposable
{
    private readonly ContentTestContext _context = new();

    public void Dispose() => _context.Dispose();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Written_bytes_are_stored_under_the_two_character_prefix_of_their_sha256()
    {
        byte[] content = Encoding.UTF8.GetBytes("Hello, 內容檔案區");
        ContentStore store = _context.CreateStore();

        StoredContent stored = await store.WriteAsync(content, Cancellation);

        string expected = Convert.ToHexStringLower(SHA256.HashData(content));
        Assert.Equal(expected, stored.Hash.Value);
        Assert.Equal(content.Length, stored.Length);
        Assert.Equal(Path.Combine(_context.ContentDirectory, expected[..2], expected), _context.PathOf(stored.Hash));
        Assert.Equal(content, await File.ReadAllBytesAsync(_context.PathOf(stored.Hash), Cancellation));
        Assert.Empty(_context.TemporaryFiles());
    }

    [Fact]
    public async Task Stream_and_bytes_of_the_same_content_share_one_file()
    {
        byte[] content = RandomContent(seed: 1, length: 300_000);
        ContentStore store = _context.CreateStore();

        StoredContent fromStream = await store.WriteAsync(new MemoryStream(content), Cancellation);
        StoredContent fromBytes = await store.WriteAsync(content, Cancellation);

        Assert.Equal(fromStream, fromBytes);
        Assert.Equal(content.Length, fromStream.Length);
        Assert.Equal([_context.RelativePathOf(fromStream.Hash)], _context.AllFiles());
    }

    [Fact]
    public async Task Empty_content_is_stored_as_the_hash_of_nothing()
    {
        StoredContent stored = await _context.CreateStore().WriteAsync(Stream.Null, Cancellation);

        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", stored.Hash.Value);
        Assert.Equal(0, stored.Length);
        Assert.True(File.Exists(_context.PathOf(stored.Hash)));
    }

    [Fact]
    public async Task Concurrent_writes_of_the_same_content_leave_one_file_and_no_temporary_files()
    {
        byte[] content = RandomContent(seed: 2, length: 1_000_000);
        ContentStore store = _context.CreateStore();
        using var start = new ManualResetEventSlim();

        Task<StoredContent>[] writes =
        [
            .. Enumerable.Range(0, 16).Select(index => Task.Run(
                async () =>
                {
                    start.Wait(Cancellation);
                    return index % 2 == 0
                        ? await store.WriteAsync(new MemoryStream(content), Cancellation)
                        : await store.WriteAsync(content, Cancellation);
                },
                Cancellation)),
        ];
        start.Set();
        StoredContent[] results = await Task.WhenAll(writes);

        Assert.Single(results.Distinct());
        Assert.Equal([_context.RelativePathOf(results[0].Hash)], _context.AllFiles());
        Assert.Equal(content, await File.ReadAllBytesAsync(_context.PathOf(results[0].Hash), Cancellation));
    }

    [Fact]
    public async Task Failed_stream_leaves_neither_a_temporary_file_nor_content()
    {
        ContentStore store = _context.CreateStore();

        await Assert.ThrowsAsync<IOException>(() => store.WriteAsync(new FailingStream(failAfter: 200_000), Cancellation));

        Assert.Empty(_context.AllFiles());
    }

    [Fact]
    public async Task Cancelled_write_leaves_no_temporary_file()
    {
        ContentStore store = _context.CreateStore();
        using var cancellation = new CancellationTokenSource();
        var content = new FailingStream(failAfter: long.MaxValue, onRead: cancellation.Cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.WriteAsync(content, cancellation.Token));

        Assert.Empty(_context.AllFiles());
    }

    [Fact]
    public async Task Stored_content_opens_read_only_and_can_be_read_by_several_readers_at_once()
    {
        byte[] content = RandomContent(seed: 3, length: 10_000);
        ContentStore store = _context.CreateStore();
        StoredContent stored = await store.WriteAsync(content, Cancellation);

        Assert.True(store.TryOpenRead(stored.Hash, out Stream? first));
        using (first)
        {
            Assert.True(store.TryOpenRead(stored.Hash, out Stream? second));
            using (second)
            {
                using var other = new FileStream(_context.PathOf(stored.Hash), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                Assert.False(first.CanWrite);
                var copy = new MemoryStream();
                await second.CopyToAsync(copy, Cancellation);
                Assert.Equal(content, copy.ToArray());
            }
        }
    }

    [Fact]
    public async Task Missing_content_is_reported_as_not_found_instead_of_throwing()
    {
        ContentStore store = _context.CreateStore();
        StoredContent stored = await store.WriteAsync(RandomContent(seed: 4, length: 100), Cancellation);
        File.Delete(_context.PathOf(stored.Hash));

        Assert.False(store.TryOpenRead(stored.Hash, out Stream? stream));
        Assert.Null(stream);
        Assert.False(store.TryOpenRead(ContentHash.FromSha256(SHA256.HashData([9, 9, 9])), out _));
    }

    [Fact]
    public async Task Cleanup_deletes_unreferenced_files_from_before_startup_and_keeps_the_rest()
    {
        ContentStore previousRun = _context.CreateStore();
        StoredContent orphan = await previousRun.WriteAsync(RandomContent(seed: 5, length: 1_234), Cancellation);
        StoredContent cached = await previousRun.WriteAsync(RandomContent(seed: 6, length: 2_000), Cancellation);
        StoredContent draft = await previousRun.WriteAsync(RandomContent(seed: 7, length: 3_000), Cancellation);
        foreach (StoredContent stored in new[] { orphan, cached, draft })
        {
            ContentTestContext.MarkCreatedBeforeStartup(_context.PathOf(stored.Hash));
        }

        await _context.ReferenceAsync(cached.Hash, evictable: true);
        await _context.ReferenceAsync(draft.Hash, evictable: false);
        ContentStore thisRun = _context.CreateStore();
        DateTimeOffset startedAt = ContentTestContext.StartedAt;

        // 本次啟動之後才建立、交易還沒有提交參照的檔案
        StoredContent pending = await _context.CreateStore().WriteAsync(RandomContent(seed: 8, length: 4_000), Cancellation);

        ContentCleanupResult result = await thisRun.CleanUpAsync(_context.Sources, _context.Storage, startedAt, Cancellation);

        Assert.Equal(new ContentCleanupResult(DeletedFiles: 1, FreedBytes: 1_234, FailedDeletions: 0), result);
        Assert.Equal(
            new[] { cached, draft, pending }.Select(stored => _context.RelativePathOf(stored.Hash)).Order(StringComparer.Ordinal),
            _context.AllFiles());
    }

    [Fact]
    public async Task Cleanup_deletes_every_temporary_file_and_removes_empty_prefix_folders()
    {
        Directory.CreateDirectory(_context.TemporaryDirectory);
        await File.WriteAllBytesAsync(Path.Combine(_context.TemporaryDirectory, "a"), new byte[100], Cancellation);
        await File.WriteAllBytesAsync(Path.Combine(_context.TemporaryDirectory, "b"), new byte[50], Cancellation);
        StoredContent orphan = await _context.CreateStore().WriteAsync(RandomContent(seed: 9, length: 10), Cancellation);
        ContentTestContext.MarkCreatedBeforeStartup(_context.PathOf(orphan.Hash));
        string prefixFolder = Path.GetDirectoryName(_context.PathOf(orphan.Hash))!;
        Directory.CreateDirectory(Path.Combine(_context.ContentDirectory, "ff"));

        ContentCleanupResult result = await _context.CreateStore().CleanUpAsync(_context.Sources, _context.Storage, ContentTestContext.StartedAt, Cancellation);

        Assert.Equal(new ContentCleanupResult(DeletedFiles: 3, FreedBytes: 160, FailedDeletions: 0), result);
        Assert.Empty(_context.AllFiles());
        Assert.False(Directory.Exists(prefixFolder));
        Assert.False(Directory.Exists(Path.Combine(_context.ContentDirectory, "ff")));
    }

    [Fact]
    public async Task Cleanup_leaves_files_it_did_not_write_alone()
    {
        Directory.CreateDirectory(Path.Combine(_context.ContentDirectory, "ab"));
        string[] foreign =
        [
            Path.Combine(_context.ContentDirectory, "ab", "notes.txt"),
            Path.Combine(_context.ContentDirectory, "ab", "cd" + new string('0', 62)),
            Path.Combine(_context.ContentDirectory, "readme.txt"),
        ];
        foreach (string path in foreign)
        {
            await File.WriteAllTextAsync(path, "x", Cancellation);
            ContentTestContext.MarkCreatedBeforeStartup(path);
        }

        ContentCleanupResult result = await _context.CreateStore().CleanUpAsync(_context.Sources, _context.Storage, ContentTestContext.StartedAt, Cancellation);

        Assert.Equal(default, result);
        Assert.All(foreign, path => Assert.True(File.Exists(path), path));
    }

    [Fact]
    public async Task Cleanup_of_a_store_that_was_never_used_does_nothing()
    {
        ContentCleanupResult result = await _context.CreateStore().CleanUpAsync(_context.Sources, _context.Storage, ContentTestContext.StartedAt, Cancellation);

        Assert.Equal(default, result);
        Assert.False(Directory.Exists(_context.ContentDirectory));
    }

    [Fact]
    public async Task File_being_read_is_skipped_without_throwing_and_deleted_by_a_later_cleanup()
    {
        StoredContent orphan = await _context.CreateStore().WriteAsync(RandomContent(seed: 10, length: 500), Cancellation);
        ContentTestContext.MarkCreatedBeforeStartup(_context.PathOf(orphan.Hash));
        ContentStore store = _context.CreateStore();

        ContentCleanupResult whileReading;
        Assert.True(store.TryOpenRead(orphan.Hash, out Stream? stream));
        using (stream)
        {
            whileReading = await store.CleanUpAsync(_context.Sources, _context.Storage, ContentTestContext.StartedAt, Cancellation);
        }

        ContentCleanupResult later = await store.CleanUpAsync(_context.Sources, _context.Storage, ContentTestContext.StartedAt, Cancellation);

        Assert.Equal(new ContentCleanupResult(DeletedFiles: 0, FreedBytes: 0, FailedDeletions: 1), whileReading);
        Assert.Equal(new ContentCleanupResult(DeletedFiles: 1, FreedBytes: 500, FailedDeletions: 0), later);
        Assert.Empty(_context.AllFiles());
    }

    [Fact]
    public async Task Old_orphan_written_again_during_this_run_survives_cleanup_until_its_reference_is_committed()
    {
        byte[] content = RandomContent(seed: 11, length: 700);
        StoredContent orphan = await _context.CreateStore().WriteAsync(content, Cancellation);
        ContentTestContext.MarkCreatedBeforeStartup(_context.PathOf(orphan.Hash));
        ContentStore thisRun = _context.CreateStore();

        // 這次執行再次下載了相同的內容：檔案已經存在，寫入只是確認它；參照在之後的交易才提交
        StoredContent again = await thisRun.WriteAsync(content, Cancellation);
        ContentCleanupResult result = await thisRun.CleanUpAsync(_context.Sources, _context.Storage, ContentTestContext.StartedAt, Cancellation);

        Assert.Equal(orphan, again);
        Assert.Equal(default, result);
        Assert.True(File.Exists(_context.PathOf(orphan.Hash)));
    }

    [Fact]
    public async Task Cleanup_racing_with_a_write_of_the_same_old_orphan_never_loses_the_written_file()
    {
        byte[] content = RandomContent(seed: 12, length: 50_000);
        for (int iteration = 0; iteration < 30; iteration++)
        {
            StoredContent orphan = await _context.CreateStore().WriteAsync(content, Cancellation);
            ContentTestContext.MarkCreatedBeforeStartup(_context.PathOf(orphan.Hash));
            ContentStore thisRun = _context.CreateStore();

            Task<ContentCleanupResult> cleanup = Task.Run(() => thisRun.CleanUpAsync(_context.Sources, _context.Storage, ContentTestContext.StartedAt, Cancellation), Cancellation);
            Task<StoredContent> write = Task.Run(() => thisRun.WriteAsync(content, Cancellation), Cancellation);
            await Task.WhenAll(cleanup, write);

            Assert.True(File.Exists(_context.PathOf((await write).Hash)), $"Iteration {iteration}: the hash returned by the write must name an existing file.");
            Assert.Empty(_context.TemporaryFiles());
        }
    }

    [Fact]
    public async Task Deleting_after_eviction_removes_only_candidates_that_no_source_references()
    {
        ContentStore previousRun = _context.CreateStore();
        StoredContent evicted = await previousRun.WriteAsync(RandomContent(seed: 13, length: 1_000), Cancellation);
        StoredContent sharedWithAnotherMessage = await previousRun.WriteAsync(RandomContent(seed: 14, length: 2_000), Cancellation);
        StoredContent attachedToDraft = await previousRun.WriteAsync(RandomContent(seed: 15, length: 3_000), Cancellation);
        StoredContent notACandidate = await previousRun.WriteAsync(RandomContent(seed: 16, length: 4_000), Cancellation);
        await _context.ReferenceAsync(sharedWithAnotherMessage.Hash, evictable: true);
        await _context.ReferenceAsync(attachedToDraft.Hash, evictable: false);
        ContentHash neverStored = ContentHash.FromSha256(SHA256.HashData([1, 2, 3]));

        ContentCleanupResult result = await _context.CreateStore().DeleteUnreferencedAsync(
            [evicted.Hash, evicted.Hash, sharedWithAnotherMessage.Hash, attachedToDraft.Hash, neverStored],
            _context.Sources,
            _context.Storage,
            Cancellation);

        Assert.Equal(new ContentCleanupResult(DeletedFiles: 1, FreedBytes: 1_000, FailedDeletions: 0), result);
        Assert.Equal(
            new[] { sharedWithAnotherMessage, attachedToDraft, notACandidate }.Select(stored => _context.RelativePathOf(stored.Hash)).Order(StringComparer.Ordinal),
            _context.AllFiles());
    }

    [Fact]
    public async Task Content_referenced_by_a_source_that_is_not_evictable_is_never_deleted()
    {
        ContentStore previousRun = _context.CreateStore();
        StoredContent draftBody = await previousRun.WriteAsync(RandomContent(seed: 17, length: 100), Cancellation);
        StoredContent outboxAttachment = await previousRun.WriteAsync(RandomContent(seed: 18, length: 200), Cancellation);
        foreach (StoredContent stored in new[] { draftBody, outboxAttachment })
        {
            ContentTestContext.MarkCreatedBeforeStartup(_context.PathOf(stored.Hash));
            await _context.ReferenceAsync(stored.Hash, evictable: false);
        }

        // 同一份內容也曾被可回收的來源參照，回收移除了那個參照
        await _context.ReferenceAsync(draftBody.Hash, evictable: true);
        await _context.UnreferenceAsync(draftBody.Hash);
        await _context.ReferenceAsync(draftBody.Hash, evictable: false);
        ContentStore store = _context.CreateStore();

        ContentCleanupResult evicted = await store.DeleteUnreferencedAsync([draftBody.Hash, outboxAttachment.Hash], _context.Sources, _context.Storage, Cancellation);
        ContentCleanupResult cleaned = await store.CleanUpAsync(_context.Sources, _context.Storage, ContentTestContext.StartedAt, Cancellation);

        Assert.Equal(default, evicted);
        Assert.Equal(default, cleaned);
        Assert.Equal(
            new[] { draftBody, outboxAttachment }.Select(stored => _context.RelativePathOf(stored.Hash)).Order(StringComparer.Ordinal),
            _context.AllFiles());
    }

    [Fact]
    public async Task Content_written_during_this_run_is_not_deleted_after_eviction_until_the_next_startup()
    {
        ContentStore store = _context.CreateStore();
        StoredContent stored = await store.WriteAsync(RandomContent(seed: 19, length: 300), Cancellation);

        ContentCleanupResult result = await store.DeleteUnreferencedAsync([stored.Hash], _context.Sources, _context.Storage, Cancellation);

        Assert.Equal(default, result);
        Assert.True(File.Exists(_context.PathOf(stored.Hash)));
    }

    [Fact]
    public async Task Cleanup_requires_at_least_one_reference_source()
    {
        ContentStore store = _context.CreateStore();

        await Assert.ThrowsAsync<ArgumentException>(() => store.CleanUpAsync([], _context.Storage, ContentTestContext.StartedAt, Cancellation));
        await Assert.ThrowsAsync<ArgumentException>(() => store.DeleteUnreferencedAsync([], [], _context.Storage, Cancellation));
    }

    [Fact]
    public async Task Logs_carry_counts_and_hash_prefixes_but_never_a_full_hash()
    {
        StoredContent held = await _context.CreateStore().WriteAsync(RandomContent(seed: 20, length: 10), Cancellation);
        StoredContent deleted = await _context.CreateStore().WriteAsync(RandomContent(seed: 21, length: 20), Cancellation);
        ContentTestContext.MarkCreatedBeforeStartup(_context.PathOf(held.Hash));
        ContentTestContext.MarkCreatedBeforeStartup(_context.PathOf(deleted.Hash));
        ContentStore store = _context.CreateStore();

        Assert.True(store.TryOpenRead(held.Hash, out Stream? stream));
        using (stream)
        {
            await store.CleanUpAsync(_context.Sources, _context.Storage, ContentTestContext.StartedAt, Cancellation);
        }

        IReadOnlyList<string> messages = _context.Logger.Messages;
        Assert.Contains(messages, message => message.Contains(held.Hash.ToShortString(), StringComparison.Ordinal));
        Assert.Contains(messages, message => message.Contains("1 file(s)", StringComparison.Ordinal));
        Assert.DoesNotContain(messages, message => message.Contains(held.Hash.Value, StringComparison.Ordinal) || message.Contains(deleted.Hash.Value, StringComparison.Ordinal));
    }

    private static byte[] RandomContent(int seed, int length)
    {
        byte[] content = new byte[length];
        new Random(seed).NextBytes(content);
        return content;
    }

    /// <summary>讀到指定的位元組數之後擲出 I/O 例外；每次讀取前呼叫 <c>onRead</c>。</summary>
    private sealed class FailingStream(long failAfter, Action? onRead = null) : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            onRead?.Invoke();
            if (_position >= failAfter)
            {
                throw new IOException("The source failed.");
            }

            int read = (int)Math.Min(count, failAfter - _position);
            buffer.AsSpan(offset, read).Fill(0x5A);
            _position += read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
