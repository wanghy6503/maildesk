using System.Net.NetworkInformation;

namespace MailDesk.Infrastructure.Sync;

/// <summary>作業系統回報的網路可用性。</summary>
public interface INetworkAvailability
{
    /// <summary>目前有可用的網路。</summary>
    bool IsAvailable { get; }

    /// <summary>訂閱可用性的改變；處理常式收到新的值，可能在任何執行緒上呼叫。釋放傳回值即取消訂閱。</summary>
    IDisposable Subscribe(Action<bool> changed);
}

/// <summary>以 <see cref="NetworkChange"/> 與 <see cref="NetworkInterface.GetIsNetworkAvailable"/> 取得網路可用性。</summary>
public sealed class SystemNetworkAvailability : INetworkAvailability
{
    public bool IsAvailable => NetworkInterface.GetIsNetworkAvailable();

    public IDisposable Subscribe(Action<bool> changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        NetworkAvailabilityChangedEventHandler handler = (_, e) => changed(e.IsAvailable);
        NetworkChange.NetworkAvailabilityChanged += handler;
        return new Subscription(() => NetworkChange.NetworkAvailabilityChanged -= handler);
    }

    private sealed class Subscription(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
