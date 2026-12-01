using System.Windows;

namespace MailDesk.DesignSystem.Overlays;

/// <summary>
/// 視窗中無法被同一個視窗的其他元素蓋住的區域，例如承載瀏覽器引擎的子視窗。
/// 需要遮罩整個視窗的介面開啟期間，這種區域改為顯示自己的靜態畫面。
/// </summary>
public interface ICoverableRegion
{
    /// <summary>
    /// 把即時內容換成靜態畫面；工作完成時靜態畫面已經在畫面上。重複呼叫沒有額外效果。
    /// 無法取得畫面時以底色填滿，不得因此失敗。
    /// </summary>
    Task CoverAsync();

    /// <summary>換回即時內容。尚未被蓋住時呼叫沒有效果。</summary>
    void Uncover();
}

/// <summary>
/// 一個視窗內所有 <see cref="ICoverableRegion"/> 的協調者。
/// 強制回應的介面在顯示之前要求蓋住，關閉之後釋放；可以巢狀使用，全部釋放後區域才換回即時內容。
/// </summary>
/// <remarks>只能在視窗所屬的介面執行緒上使用。</remarks>
public sealed class OverlayCoordinator
{
    private static readonly DependencyProperty CoordinatorProperty = DependencyProperty.RegisterAttached(
        "Coordinator", typeof(OverlayCoordinator), typeof(OverlayCoordinator));

    private readonly List<ICoverableRegion> _regions = [];
    private int _holders;
    private Task _covering = Task.CompletedTask;

    private OverlayCoordinator()
    {
    }

    public bool IsCovered => _holders > 0;

    /// <summary>取得視窗的協調者；每個視窗只有一個。</summary>
    public static OverlayCoordinator For(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.GetValue(CoordinatorProperty) is not OverlayCoordinator coordinator)
        {
            coordinator = new OverlayCoordinator();
            window.SetValue(CoordinatorProperty, coordinator);
        }

        return coordinator;
    }

    /// <summary>登記一個區域；處置回傳的物件即取消登記。目前正被蓋住時，新登記的區域立即跟著被蓋住。</summary>
    public IDisposable Register(ICoverableRegion region)
    {
        ArgumentNullException.ThrowIfNull(region);

        _regions.Add(region);
        if (IsCovered)
        {
            _ = region.CoverAsync();
        }

        return new Releaser(() => _regions.Remove(region));
    }

    /// <summary>
    /// 蓋住所有已登記的區域。工作完成時每個區域都已經顯示靜態畫面，可以安全地顯示遮罩。
    /// 處置回傳的物件即釋放；最後一個持有者釋放後，區域換回即時內容。
    /// </summary>
    public async Task<IDisposable> CoverAsync()
    {
        _holders++;
        try
        {
            if (_holders == 1)
            {
                _covering = Task.WhenAll(_regions.ToArray().Select(region => region.CoverAsync()));
            }

            // 較晚到的要求等待同一次蓋住完成，不會在區域還沒換成靜態畫面時就返回
            await _covering;
        }
        catch
        {
            Release();
            throw;
        }

        return new Releaser(Release);
    }

    private void Release()
    {
        if (--_holders > 0)
        {
            return;
        }

        foreach (ICoverableRegion region in _regions.ToArray())
        {
            region.Uncover();
        }
    }

    private sealed class Releaser(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose()
        {
            // 重複處置不得讓持有者的計數多減一次
            Action? release = _release;
            _release = null;
            release?.Invoke();
        }
    }
}
