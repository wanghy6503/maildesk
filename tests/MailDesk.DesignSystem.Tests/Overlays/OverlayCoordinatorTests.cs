using System.Windows;
using MailDesk.DesignSystem.Overlays;

namespace MailDesk.DesignSystem.Tests.Overlays;

public sealed class OverlayCoordinatorTests
{
    [Fact]
    public void Each_window_has_exactly_one_coordinator()
    {
        (bool same, bool different) = WpfThread.Invoke(_ =>
        {
            var first = new Window();
            var second = new Window();
            return (ReferenceEquals(OverlayCoordinator.For(first), OverlayCoordinator.For(first)),
                !ReferenceEquals(OverlayCoordinator.For(first), OverlayCoordinator.For(second)));
        });

        Assert.True(same);
        Assert.True(different);
    }

    [Fact]
    public void Covering_covers_every_registered_region_and_releasing_uncovers_them()
    {
        (int coveredA, int coveredB, bool whileHeld, int uncoveredA, int uncoveredB, bool afterRelease) = WpfThread.Invoke(_ =>
        {
            OverlayCoordinator coordinator = OverlayCoordinator.For(new Window());
            var a = new Region();
            var b = new Region();
            coordinator.Register(a);
            coordinator.Register(b);

            IDisposable hold = coordinator.CoverAsync().GetAwaiter().GetResult();
            bool held = coordinator.IsCovered;
            int ca = a.Covers, cb = b.Covers;
            hold.Dispose();
            return (ca, cb, held, a.Uncovers, b.Uncovers, coordinator.IsCovered);
        });

        Assert.Equal((1, 1), (coveredA, coveredB));
        Assert.True(whileHeld);
        Assert.Equal((1, 1), (uncoveredA, uncoveredB));
        Assert.False(afterRelease);
    }

    [Fact]
    public void Nested_holders_keep_regions_covered_until_the_last_one_releases()
    {
        (int covers, int uncoversAfterFirstRelease, int uncoversAfterLastRelease) = WpfThread.Invoke(_ =>
        {
            OverlayCoordinator coordinator = OverlayCoordinator.For(new Window());
            var region = new Region();
            coordinator.Register(region);

            IDisposable outer = coordinator.CoverAsync().GetAwaiter().GetResult();
            IDisposable inner = coordinator.CoverAsync().GetAwaiter().GetResult();
            inner.Dispose();
            int afterFirst = region.Uncovers;
            outer.Dispose();
            return (region.Covers, afterFirst, region.Uncovers);
        });

        Assert.Equal(1, covers);
        Assert.Equal(0, uncoversAfterFirstRelease);
        Assert.Equal(1, uncoversAfterLastRelease);
    }

    [Fact]
    public void Releasing_the_same_holder_twice_does_not_release_another_holder()
    {
        (bool stillCovered, int uncovers) = WpfThread.Invoke(_ =>
        {
            OverlayCoordinator coordinator = OverlayCoordinator.For(new Window());
            var region = new Region();
            coordinator.Register(region);

            IDisposable first = coordinator.CoverAsync().GetAwaiter().GetResult();
            IDisposable second = coordinator.CoverAsync().GetAwaiter().GetResult();
            first.Dispose();
            first.Dispose();
            bool covered = coordinator.IsCovered;
            int count = region.Uncovers;
            second.Dispose();
            return (covered, count);
        });

        Assert.True(stillCovered);
        Assert.Equal(0, uncovers);
    }

    [Fact]
    public async Task Covering_does_not_complete_before_every_region_shows_its_static_picture()
    {
        (bool beforeRegionFinished, bool lateCallerBeforeRegionFinished, Task<IDisposable[]> bothRequests) = WpfThread.Invoke(_ =>
        {
            OverlayCoordinator coordinator = OverlayCoordinator.For(new Window());
            var slow = new Region { Pending = new TaskCompletionSource() };
            coordinator.Register(slow);

            Task<IDisposable> first = coordinator.CoverAsync();
            Task<IDisposable> second = coordinator.CoverAsync();
            bool firstDone = first.IsCompleted;
            bool secondDone = second.IsCompleted;
            slow.Pending.SetResult();
            return (firstDone, secondDone, Task.WhenAll(first, second));
        });

        Assert.False(beforeRegionFinished);
        Assert.False(lateCallerBeforeRegionFinished);

        // 兩個要求的後續動作排在介面執行緒上，要等上面那段程式返回之後才會執行
        IDisposable[] holders = await bothRequests.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(2, holders.Length);
    }

    [Fact]
    public void A_region_registered_while_covered_is_covered_immediately_and_uncovered_with_the_rest()
    {
        (int covers, int uncovers) = WpfThread.Invoke(_ =>
        {
            OverlayCoordinator coordinator = OverlayCoordinator.For(new Window());
            IDisposable hold = coordinator.CoverAsync().GetAwaiter().GetResult();

            var late = new Region();
            coordinator.Register(late);
            int covered = late.Covers;
            hold.Dispose();
            return (covered, late.Uncovers);
        });

        Assert.Equal(1, covers);
        Assert.Equal(1, uncovers);
    }

    [Fact]
    public void An_unregistered_region_is_left_alone()
    {
        (int covers, int uncovers) = WpfThread.Invoke(_ =>
        {
            OverlayCoordinator coordinator = OverlayCoordinator.For(new Window());
            var region = new Region();
            coordinator.Register(region).Dispose();

            coordinator.CoverAsync().GetAwaiter().GetResult().Dispose();
            return (region.Covers, region.Uncovers);
        });

        Assert.Equal(0, covers);
        Assert.Equal(0, uncovers);
    }

    [Fact]
    public void Covering_without_any_region_completes_immediately()
    {
        bool completed = WpfThread.Invoke(_ => OverlayCoordinator.For(new Window()).CoverAsync().IsCompletedSuccessfully);

        Assert.True(completed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_region_that_fails_to_cover_fails_the_request_and_leaves_nothing_held(bool throwsBeforeReturningATask)
    {
        (bool faulted, bool covered, int otherUncovers) = WpfThread.Invoke(_ =>
        {
            OverlayCoordinator coordinator = OverlayCoordinator.For(new Window());
            var healthy = new Region();
            coordinator.Register(healthy);
            coordinator.Register(new Region { Failure = new InvalidOperationException("capture failed"), ThrowsBeforeReturningATask = throwsBeforeReturningATask });

            Task<IDisposable> request = coordinator.CoverAsync();
            return (request.IsFaulted, coordinator.IsCovered, healthy.Uncovers);
        });

        Assert.True(faulted);
        Assert.False(covered);

        // 已經換成靜態畫面的區域必須換回來，否則使用者會看到一塊再也不更新的畫面
        Assert.Equal(1, otherUncovers);
    }

    private sealed class Region : ICoverableRegion
    {
        public int Covers { get; private set; }

        public int Uncovers { get; private set; }

        public TaskCompletionSource? Pending { get; init; }

        public Exception? Failure { get; init; }

        public bool ThrowsBeforeReturningATask { get; init; }

        public Task CoverAsync()
        {
            Covers++;
            if (Failure is not null)
            {
                return ThrowsBeforeReturningATask ? throw Failure : Task.FromException(Failure);
            }

            return Pending?.Task ?? Task.CompletedTask;
        }

        public void Uncover() => Uncovers++;
    }
}
