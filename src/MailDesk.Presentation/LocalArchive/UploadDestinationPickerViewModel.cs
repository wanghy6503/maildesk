using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.LocalArchive;

/// <summary>
/// 上傳目的地的選擇器：列出有伺服器的帳號的資料夾與標籤，選一個就是結果。
/// 選了目的地、取消或關閉視窗都讓 <see cref="Result"/> 完成，第一個發生的決定結果。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class UploadDestinationPickerViewModel : ObservableObject
{
    private readonly TaskCompletionSource<UploadDestination?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly StringTable _text = LocalArchiveStrings.Table;
    private UploadDestination? _selected;

    /// <param name="destinations">可以選擇的目的地，依帳號與資料夾窗格的順序；至少一個。</param>
    public UploadDestinationPickerViewModel(IReadOnlyList<UploadDestination> destinations)
    {
        ArgumentNullException.ThrowIfNull(destinations);
        if (destinations.Count == 0)
        {
            throw new ArgumentException("At least one destination is required.", nameof(destinations));
        }

        Destinations = destinations;
        _selected = destinations[0];
    }

    public string Title => _text["Upload.Destination.Title"];

    public string Message => _text["Upload.Destination.Message"];

    public string UploadText => _text["Upload.Destination.Upload"];

    public string CancelText => _text["Upload.Destination.Cancel"];

    /// <summary>可以選擇的目的地。</summary>
    public IReadOnlyList<UploadDestination> Destinations { get; }

    /// <summary>目前反白的目的地；一開始是第一個。</summary>
    public UploadDestination? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(CanUpload));
            }
        }
    }

    /// <summary>有選擇的目的地才能上傳。</summary>
    public bool CanUpload => _selected is not null;

    /// <summary>選擇的結果；取消或關閉視窗時是 <see langword="null"/>。</summary>
    public Task<UploadDestination?> Result => _result.Task;

    /// <summary>直接選定一個目的地（例如在清單中按兩下）。</summary>
    public void Choose(UploadDestination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        Selected = destination;
        _result.TrySetResult(destination);
    }

    /// <summary>以目前反白的目的地作為結果；沒有反白時不做任何事。</summary>
    /// <returns>有結果（呼叫端可以關閉視窗）。</returns>
    public bool Confirm()
    {
        if (_selected is not { } destination)
        {
            return false;
        }

        _result.TrySetResult(destination);
        return true;
    }

    /// <summary>取消；已經有結果時沒有效果。</summary>
    public void Cancel() => _result.TrySetResult(null);
}
