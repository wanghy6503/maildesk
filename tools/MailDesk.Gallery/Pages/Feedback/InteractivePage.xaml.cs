using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MailDesk.DesignSystem.Feedback;

namespace MailDesk.Gallery.Pages.Feedback;

/// <summary>
/// 以按鈕觸發各種回饋。Gallery 只參考設計系統，這裡以最簡單的計時器代替應用程式的回饋服務，
/// 用來人工檢視元件的外觀與行為；計時、暫停、倒數結果互斥等規則由回饋服務實作並測試。
/// </summary>
[GalleryPage("feedback-interactive", "回饋元件", "互動測試", Order = 490)]
public partial class InteractivePage
{
    private static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(5);
    private static readonly NotificationKind[] Kinds = [NotificationKind.Info, NotificationKind.Warning, NotificationKind.Error, NotificationKind.Success];

    private readonly Toast _toast = new();
    private readonly ToastHost _toastHost;
    private readonly DispatcherTimer _toastTimer = new() { Interval = ToastDuration };
    private readonly DispatcherTimer _countdownTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<NotificationBarItem> _notifications = [];
    private int _published;
    private int _remainingSeconds;
    private bool _countdownActive;

    public InteractivePage()
    {
        InitializeComponent();
        _toastHost = new ToastHost { Content = _toast };
        _toast.ActionClick += OnToastAction;
        _toast.CancelClick += OnToastCancel;
        _toast.CloseClick += (_, _) => CloseToast();
        _toastHost.InteractionChanged += OnToastInteraction;
        _toastTimer.Tick += (_, _) => CloseToast();
        _countdownTimer.Tick += OnCountdownTick;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Gallery 視窗中的通知位置。</summary>
    public ToastHost ToastHost => _toastHost;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 通知位置放在 Gallery 視窗根部的內容列，通知因此出現在視窗底部中央，而不是這一頁的範圍內
        if (Window.GetWindow(this)?.Content is Grid root && _toastHost.Parent is null)
        {
            Grid.SetRow(_toastHost, root.RowDefinitions.Count - 1);
            root.Children.Add(_toastHost);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _toastTimer.Stop();
        _countdownTimer.Stop();
        _toastHost.IsOpen = false;
        (_toastHost.Parent as Panel)?.Children.Remove(_toastHost);
    }

    private void OnShowToast(object sender, RoutedEventArgs e) => ShowToast("已複製郵件地址", null);

    private void OnShowUndoToast(object sender, RoutedEventArgs e) => ShowToast("已封存 3 個討論串", "復原");

    private void OnStartCountdown(object sender, RoutedEventArgs e)
    {
        _toastTimer.Stop();
        _countdownActive = true;
        _remainingSeconds = 5;
        _toast.Message = "正在傳送給王小明";
        _toast.ActionText = "立即傳送";
        _toast.CancelText = "取消";
        _toast.IsCountdown = true;
        UpdateCountdown();
        _toastHost.IsOpen = true;
        _countdownTimer.Start();
        Announce("正在傳送給王小明，5 秒後執行。");
    }

    private void ShowToast(string message, string? action)
    {
        _countdownTimer.Stop();
        _countdownActive = false;
        _toast.Message = message;
        _toast.ActionText = action;
        _toast.CancelText = null;
        _toast.IsCountdown = false;
        _toastHost.IsOpen = true;
        _toastTimer.Stop();
        _toastTimer.Start();
        Announce(action is null ? message : $"{message}。可以{action}。");
    }

    private void CloseToast()
    {
        _toastTimer.Stop();
        _countdownTimer.Stop();
        _countdownActive = false;
        _toastHost.IsOpen = false;
    }

    private void OnToastInteraction(object? sender, EventArgs e)
    {
        // 倒數不因滑鼠或焦點暫停；一般的短暫通知暫停，離開後重新計時
        if (_countdownActive)
        {
            return;
        }

        if (_toastHost.IsInteracting)
        {
            _toastTimer.Stop();
        }
        else if (_toastHost.IsOpen)
        {
            _toastTimer.Start();
        }
    }

    private void OnToastAction(object sender, RoutedEventArgs e)
    {
        LastResult.Text = _countdownActive ? "上次的結果：立即傳送" : "上次的結果：復原";
        CloseToast();
    }

    private void OnToastCancel(object sender, RoutedEventArgs e)
    {
        LastResult.Text = "上次的結果：取消傳送";
        CloseToast();
    }

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        _remainingSeconds--;
        if (_remainingSeconds <= 0)
        {
            LastResult.Text = "上次的結果：倒數結束，已傳送";
            CloseToast();
            return;
        }

        UpdateCountdown();
    }

    private void UpdateCountdown()
    {
        _toast.Detail = $"{_remainingSeconds} 秒";
        _toast.Progress = (5 - _remainingSeconds) / 5.0;
    }

    private void OnAddNotification(object sender, RoutedEventArgs e)
    {
        _published++;
        NotificationKind kind = Kinds[(_published - 1) % Kinds.Length];
        var item = new NotificationBarItem
        {
            Id = $"sample-{_published}",
            Kind = kind,
            Title = $"第 {_published} 則通知（{KindName(kind)}）",
            Message = "這是通知的說明：發生什麼事、影響什麼、可以怎麼做。",
            PrimaryActionText = "處理",
            SecondaryActionText = _published % 2 == 0 ? "稍後" : null,
        };
        _notifications.Add(item);
        ShowNotifications();
        Announce($"{item.Title}。{item.Message}");
    }

    private void OnRemoveNotification(object sender, RoutedEventArgs e)
    {
        if (_notifications.Count > 0)
        {
            _notifications.RemoveAt(_notifications.Count - 1);
            ShowNotifications();
        }
    }

    private void OnNotificationAction(object? sender, NotificationActionEventArgs e) =>
        LastResult.Text = $"上次的結果：{e.Item.Title}的第 {e.ActionIndex + 1} 個動作";

    private void OnNotificationDismissed(object? sender, NotificationActionEventArgs e)
    {
        _notifications.Remove(e.Item);
        ShowNotifications();
        LastResult.Text = $"上次的結果：關閉了{e.Item.Title}";
    }

    private void ShowNotifications() =>
        Notifications.ItemsSource = _notifications.OrderByDescending(item => item.Kind).ToArray();

    private async void OnConfirm(object sender, RoutedEventArgs e) =>
        Report(await Dialogs.ShowAsync(new ConfirmationContent("移動 2 個討論串？", "討論串會移到「工作／專案」，並從收件匣移除。", "移到「專案」", "取消")));

    private async void OnConfirmDestructive(object sender, RoutedEventArgs e) =>
        Report(await Dialogs.ShowAsync(new ConfirmationContent("永久刪除 3 個討論串？", "這些討論串會從伺服器上永久刪除，無法復原。", "永久刪除 3 個討論串", "取消")
        {
            IsDestructive = true,
            DefaultButton = DialogButton.Cancel,
            CheckBoxText = "不再詢問",
        }));

    private async void OnConfirmThreeWay(object sender, RoutedEventArgs e) =>
        Report(await Dialogs.ShowAsync(new ConfirmationContent("關閉前要儲存草稿嗎？", "不儲存就關閉時，自上次自動儲存之後的變更會遺失。", "儲存並關閉", "繼續編輯")
        {
            SecondaryText = "不儲存就關閉",
        }));

    private void Report(DialogOutcome outcome) =>
        LastResult.Text = $"上次的結果：對話框 {outcome.Button}{(outcome.IsChecked ? "，勾選了「不再詢問」" : string.Empty)}";

    private void Announce(string text)
    {
        if (Window.GetWindow(this) is { } window)
        {
            FeedbackAnnouncer.Announce(window, text);
        }
    }

    private static string KindName(NotificationKind kind) => kind switch
    {
        NotificationKind.Error => "錯誤",
        NotificationKind.Warning => "警告",
        NotificationKind.Success => "成功",
        _ => "資訊",
    };
}
