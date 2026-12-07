using MailDesk.Core.Maintenance;
using MailDesk.Presentation.Attention;

namespace MailDesk.Presentation.Tests.Attention;

/// <summary>全文索引重建的狀態轉成需要處理中心讀取的訊號。</summary>
public sealed class SearchIndexRebuildSignalTests
{
    [Fact]
    public void Only_a_cancelled_or_failed_rebuild_needs_a_rebuild()
    {
        var rebuild = new FakeRebuild();
        var signal = new SearchIndexRebuildSignal(rebuild);

        Assert.False(signal.NeedsRebuild);
        rebuild.Set(SearchIndexRebuildState.Rebuilding);
        Assert.False(signal.NeedsRebuild);
        rebuild.Set(SearchIndexRebuildState.NeedsRebuild);
        Assert.True(signal.NeedsRebuild);
    }

    [Fact]
    public void Changes_of_the_rebuild_reach_the_subscriber_until_it_unsubscribes()
    {
        var rebuild = new FakeRebuild();
        var signal = new SearchIndexRebuildSignal(rebuild);
        int changes = 0;
        void Count(object? sender, EventArgs e) => changes++;

        signal.Changed += Count;
        rebuild.Set(SearchIndexRebuildState.NeedsRebuild);
        signal.Changed -= Count;
        rebuild.Set(SearchIndexRebuildState.Idle);

        Assert.Equal(1, changes);
    }

    private sealed class FakeRebuild : ISearchIndexRebuild
    {
        public SearchIndexRebuildStatus Status { get; private set; }

        public event EventHandler? Changed;

        public Task Completion => Task.CompletedTask;

        public bool Start() => false;

        public void Cancel()
        {
        }

        public void Set(SearchIndexRebuildState state)
        {
            Status = new SearchIndexRebuildStatus(state, 0, 0);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
