using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MailDesk.Presentation.Commands;

/// <summary>
/// 把強制回應的覆蓋介面放到畫面上，由外殼提供。外殼依 ViewModel 的型別選擇檢視，記住開啟前擁有焦點的元素；
/// ViewModel 的 <see cref="OverlayViewModel.IsOpen"/> 變為 <see langword="false"/> 時移除檢視並把焦點還給該元素。
/// </summary>
public interface IOverlayPresenter
{
    void Show(OverlayViewModel overlay);
}

/// <summary>命令面板與快捷鍵速查共用的開啟與關閉。</summary>
public abstract class OverlayViewModel : ObservableObject
{
    private readonly IOverlayPresenter _presenter;
    private bool _isOpen;

    protected OverlayViewModel(IOverlayPresenter presenter)
    {
        _presenter = presenter;
        CloseCommand = new RelayCommand(Close);
    }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public IRelayCommand CloseCommand { get; }

    /// <summary>以目前的狀態重新整理內容並開啟；已經開啟時只重新整理，不重複顯示。</summary>
    public void Open()
    {
        Refresh();
        if (IsOpen)
        {
            return;
        }

        IsOpen = true;
        _presenter.Show(this);
    }

    public void Close() => IsOpen = false;

    /// <summary>開啟前重新取得內容：命令的可用性與生效的綁定都可能在上次開啟之後改變。</summary>
    protected abstract void Refresh();
}
