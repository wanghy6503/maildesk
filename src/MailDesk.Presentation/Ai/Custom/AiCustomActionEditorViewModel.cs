using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Custom;
using MailDesk.Presentation.Ai.Reading;

namespace MailDesk.Presentation.Ai.Custom;

/// <summary>
/// 一個自訂動作的編輯器：名稱、指示、適用範圍、輸出類型與模型，以及「預覽將送出的內容」。
/// 欄位以 <see cref="AiCustomActionRules"/> 的規則檢查（名稱與指示必填、長度上限、至少一種範圍）；以「儲存」寫入，任何實際的修改都讓版本加一。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class AiCustomActionEditorViewModel : ObservableObject
{
    private readonly AiSettingsServices _services;
    private readonly IAiCustomActionService? _actions;
    private readonly bool _alwaysDirty;
    private AiCustomAction? _saved;
    private AiCustomActionDraft _initial;
    private string _name = string.Empty;
    private string _instructions = string.Empty;
    private bool _message;
    private bool _thread;
    private bool _selection;
    private bool _draft;
    private AiOption<AiCustomActionOutput> _output;
    private AiOption<AiModelProfileId?> _model;
    private AiOption<AiCustomActionScopes> _previewScope;
    private string? _saveError;
    private string? _previewText;
    private string? _previewDetails;
    private string? _previewMessage;

    /// <param name="services">設定服務（儲存與模型清單）。</param>
    /// <param name="actions">自訂動作的服務（預覽）；沒有時不能預覽。</param>
    /// <param name="saved">已保存的自訂動作；新增時為 <see langword="null"/>（欄位是空的，適用於整串、輸出文字）。</param>
    internal AiCustomActionEditorViewModel(AiSettingsServices services, IAiCustomActionService? actions, AiCustomAction? saved)
    {
        _services = services;
        _actions = actions;
        _saved = saved;
        _alwaysDirty = saved is null;
        Outputs = [.. Enum.GetValues<AiCustomActionOutput>().Select(output => new AiOption<AiCustomActionOutput>(output, AiCustomActionText.Output(output)))];
        PreviewScopes = [.. AiCustomActionText.EachScope.Select(scope => new AiOption<AiCustomActionScopes>(scope, AiCustomActionText.Scope(scope)))];
        _output = Outputs[0];
        _previewScope = PreviewScopes[1];
        _model = new AiOption<AiModelProfileId?>(null, string.Empty);
        RefreshModels(services.Settings.Current);
        _initial = saved is { } action ? DraftOf(action) : new AiCustomActionDraft(string.Empty, string.Empty, AiCustomActionScopes.Thread, AiCustomActionOutput.Text);
        Load(_initial);
        PreviewCommand = new RelayCommand(Preview, () => CanPreview);
        ClosePreviewCommand = new RelayCommand(ClosePreview);
    }

    /// <summary>還沒有保存的新自訂動作。</summary>
    public bool IsNew => _saved is null;

    /// <summary>已保存的自訂動作的識別碼；新增時為 <see langword="null"/>。</summary>
    public AiCustomActionId? Action => _saved?.Id;

    /// <summary>編輯器的標題：已保存的名稱，或「新的自訂動作」。</summary>
    public string Heading => _saved is { } saved ? saved.Name : AiCustomActionStrings.Get("Editor.NewHeading");

    /// <summary>已保存的版本；新增時為 <see langword="null"/>。</summary>
    public string? VersionText => _saved is { } saved ? AiCustomActionStrings.Format("Editor.Version", saved.Version) : null;

    public string NameLabel { get; } = AiCustomActionStrings.Get("Editor.Name");

    public string NameHelp { get; } = AiCustomActionStrings.Get("Editor.Name.Help");

    public string InstructionsLabel { get; } = AiCustomActionStrings.Get("Editor.Instructions");

    public string InstructionsHelp { get; } = AiCustomActionStrings.Get("Editor.Instructions.Help");

    public string ScopesLabel { get; } = AiCustomActionStrings.Get("Editor.Scopes");

    public string MessageLabel { get; } = AiCustomActionText.Scope(AiCustomActionScopes.Message);

    public string ThreadLabel { get; } = AiCustomActionText.Scope(AiCustomActionScopes.Thread);

    public string SelectionLabel { get; } = AiCustomActionText.Scope(AiCustomActionScopes.Selection);

    public string DraftLabel { get; } = AiCustomActionText.Scope(AiCustomActionScopes.Draft);

    public string OutputLabel { get; } = AiCustomActionStrings.Get("Editor.Output");

    public string ModelLabel { get; } = AiCustomActionStrings.Get("Editor.Model");

    public string PreviewLabel { get; } = AiCustomActionStrings.Get("Preview.Button");

    public string PreviewScopeLabel { get; } = AiCustomActionStrings.Get("Preview.Scope");

    public string PreviewTitle { get; } = AiCustomActionStrings.Get("Preview.Title");

    public string PreviewNote { get; } = AiCustomActionStrings.Get("Preview.Note");

    public string ClosePreviewLabel { get; } = AiCustomActionStrings.Get("Preview.Close");

    public string Name
    {
        get => _name;
        set => Edit(ref _name, value ?? string.Empty);
    }

    public string? NameError => Problems switch
    {
        var problems when problems.HasFlag(AiCustomActionProblems.NameRequired) => AiCustomActionStrings.Get("Editor.NameRequired"),
        var problems when problems.HasFlag(AiCustomActionProblems.NameTooLong) => AiCustomActionStrings.Format("Editor.NameTooLong", AiCustomActionRules.MaxNameLength),
        _ => null,
    };

    /// <summary>使用者的指示（多行）。</summary>
    public string Instructions
    {
        get => _instructions;
        set => Edit(ref _instructions, value ?? string.Empty);
    }

    public string? InstructionsError => Problems switch
    {
        var problems when problems.HasFlag(AiCustomActionProblems.InstructionsRequired) => AiCustomActionStrings.Get("Editor.InstructionsRequired"),
        var problems when problems.HasFlag(AiCustomActionProblems.InstructionsTooLong) => AiCustomActionStrings.Format("Editor.InstructionsTooLong", AiCustomActionRules.MaxInstructionsLength),
        _ => null,
    };

    /// <summary>指示的長度與上限，例如「120 / 4,000 個字元」（以送出時的正規化計算）。</summary>
    public string InstructionsCountText => AiCustomActionStrings.Format(
        "Editor.InstructionsCount",
        AiCustomActionRules.Normalize(BuildDraft()).Instructions.Length.ToString("N0", CultureInfo.CurrentCulture),
        AiCustomActionRules.MaxInstructionsLength.ToString("N0", CultureInfo.CurrentCulture));

    public bool AppliesToMessage
    {
        get => _message;
        set => Edit(ref _message, value);
    }

    public bool AppliesToThread
    {
        get => _thread;
        set => Edit(ref _thread, value);
    }

    public bool AppliesToSelection
    {
        get => _selection;
        set => Edit(ref _selection, value);
    }

    public bool AppliesToDraft
    {
        get => _draft;
        set => Edit(ref _draft, value);
    }

    public string? ScopeError => Problems.HasFlag(AiCustomActionProblems.ScopeRequired) ? AiCustomActionStrings.Get("Editor.ScopeRequired") : null;

    public IReadOnlyList<AiOption<AiCustomActionOutput>> Outputs { get; }

    public AiOption<AiCustomActionOutput> Output
    {
        get => _output;
        set
        {
            if (value is not null)
            {
                Edit(ref _output, value);
            }
        }
    }

    /// <summary>模型的選項：「自訂動作的預設（名稱）」與每個模型設定檔。</summary>
    public ObservableCollection<AiOption<AiModelProfileId?>> Models { get; } = [];

    public AiOption<AiModelProfileId?> Model
    {
        get => _model;
        set
        {
            if (value is not null)
            {
                Edit(ref _model, value);
            }
        }
    }

    /// <summary>儲存被拒絕的原因；下一次修改時清除。</summary>
    public string? SaveError
    {
        get => _saveError;
        private set => SetProperty(ref _saveError, value);
    }

    /// <summary>有未儲存的變更（新增中的自訂動作一律是）。</summary>
    public bool IsDirty => _alwaysDirty || AiCustomActionRules.Normalize(BuildDraft()) != AiCustomActionRules.Normalize(_initial);

    /// <summary>內容可以儲存。</summary>
    public bool IsValid => Problems == AiCustomActionProblems.None;

    /// <summary>預覽的範圍：每一種範圍；預設是整串。</summary>
    public IReadOnlyList<AiOption<AiCustomActionScopes>> PreviewScopes { get; }

    public AiOption<AiCustomActionScopes> PreviewScope
    {
        get => _previewScope;
        set
        {
            if (value is not null && SetProperty(ref _previewScope, value))
            {
                ClosePreview();
            }
        }
    }

    /// <summary>有自訂動作的服務，而且指示不是空白：可以預覽。</summary>
    public bool CanPreview => _actions is not null && !Problems.HasFlag(AiCustomActionProblems.InstructionsRequired);

    public IRelayCommand PreviewCommand { get; }

    public IRelayCommand ClosePreviewCommand { get; }

    /// <summary>預覽的完整文字（固定指令、使用者的指示與代替資料的說明）；沒有預覽時為 <see langword="null"/>。</summary>
    public string? PreviewText
    {
        get => _previewText;
        private set
        {
            if (SetProperty(ref _previewText, value))
            {
                OnPropertyChanged(nameof(HasPreview));
            }
        }
    }

    public bool HasPreview => _previewText is not null;

    /// <summary>預覽的端點、模型與估計的大小。</summary>
    public string? PreviewDetails
    {
        get => _previewDetails;
        private set => SetProperty(ref _previewDetails, value);
    }

    /// <summary>無法預覽的原因（例如尚未設定 AI）；沒有時為 <see langword="null"/>。</summary>
    public string? PreviewMessage
    {
        get => _previewMessage;
        private set => SetProperty(ref _previewMessage, value);
    }

    private AiCustomActionProblems Problems => AiCustomActionRules.Validate(BuildDraft());

    /// <summary>欄位組成的內容（不論是否合法）。</summary>
    public AiCustomActionDraft BuildDraft() => new(
        _name,
        _instructions,
        (_message ? AiCustomActionScopes.Message : AiCustomActionScopes.None)
            | (_thread ? AiCustomActionScopes.Thread : AiCustomActionScopes.None)
            | (_selection ? AiCustomActionScopes.Selection : AiCustomActionScopes.None)
            | (_draft ? AiCustomActionScopes.Draft : AiCustomActionScopes.None),
        _output.Value,
        _model.Value);

    /// <summary>保存：新增或修改自訂動作。</summary>
    /// <returns>保存之後的自訂動作。</returns>
    /// <exception cref="ArgumentException">內容不合法（例如選的模型設定檔已被刪除）。</exception>
    /// <exception cref="KeyNotFoundException">自訂動作已被刪除。</exception>
    internal AiCustomAction Save()
    {
        AiCustomActionDraft draft = BuildDraft();
        return _saved is { } saved ? _services.Settings.UpdateCustomAction(saved.Id, draft) : _services.Settings.AddCustomAction(draft);
    }

    /// <summary>保存被拒絕時就地說明。</summary>
    internal void ShowSaveError() => SaveError = AiCustomActionStrings.Get("Editor.Rejected");

    /// <summary>
    /// 設定在別處改變：模型清單重新列出；自訂動作改變時，沒有未儲存的變更就以保存的內容重新顯示，否則只更新版本與比較的基準。
    /// </summary>
    internal void Sync(AiSettings settings, AiCustomAction? saved)
    {
        bool dirty = IsDirty;
        RefreshModels(settings);
        if (saved is not null)
        {
            _saved = saved;
            _initial = DraftOf(saved);
            if (!dirty)
            {
                Load(_initial);
            }
        }

        OnPropertyChanged(string.Empty);
        PreviewCommand.NotifyCanExecuteChanged();
    }

    /// <summary>保存的自訂動作對應的內容（用來比較有沒有變更）。</summary>
    internal static AiCustomActionDraft DraftOf(AiCustomAction action) => new(action.Name, action.Instructions, action.Scopes, action.Output, action.Model);

    private void Load(AiCustomActionDraft draft)
    {
        _name = draft.Name;
        _instructions = draft.Instructions;
        _message = draft.Scopes.HasFlag(AiCustomActionScopes.Message);
        _thread = draft.Scopes.HasFlag(AiCustomActionScopes.Thread);
        _selection = draft.Scopes.HasFlag(AiCustomActionScopes.Selection);
        _draft = draft.Scopes.HasFlag(AiCustomActionScopes.Draft);
        _output = Outputs.FirstOrDefault(option => option.Value == draft.Output) ?? Outputs[0];
        _model = Models.FirstOrDefault(option => option.Value == draft.Model) ?? Models[0];
    }

    /// <summary>模型的選項；目前選的模型設定檔不存在時回到預設。</summary>
    private void RefreshModels(AiSettings settings)
    {
        AiModelProfileId? selected = _model.Value;
        string defaultText = settings.ModelFor(AiAction.CustomAction) is { } profile
            ? AiCustomActionStrings.Format("Model.Default", profile.DisplayName)
            : AiCustomActionStrings.Get("Model.DefaultUnset");
        Models.Clear();
        Models.Add(new AiOption<AiModelProfileId?>(null, defaultText));
        foreach (AiModelProfile model in settings.Models)
        {
            Models.Add(new AiOption<AiModelProfileId?>(model.Id, model.DisplayName));
        }

        _model = Models.FirstOrDefault(option => option.Value == selected) ?? Models[0];
    }

    private void Edit<T>(ref T field, T value)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            SaveError = null;
            ClosePreview();
            OnPropertyChanged(string.Empty);
            PreviewCommand?.NotifyCanExecuteChanged();
        }
    }

    /// <summary>以目前的欄位（可以尚未儲存）與選的範圍建構範本的預覽；不讀取任何郵件、不執行任何 AI。</summary>
    private void Preview()
    {
        if (_actions is null)
        {
            return;
        }

        AiCustomActionScopes scope = _previewScope.Value;
        AiRequestPreview? preview;
        try
        {
            preview = _actions.PreviewTemplate(BuildDraft(), scope, AiReadingText.InterfaceLanguage(), AiCustomActionStrings.Get("Placeholder." + scope));
        }
#pragma warning disable CA1031 // 預覽的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            PreviewText = null;
            PreviewDetails = null;
            PreviewMessage = AiStrings.Get("Failed");
            return;
        }

        if (preview is null)
        {
            PreviewText = null;
            PreviewDetails = null;
            PreviewMessage = AiCustomActionStrings.Get("Preview.Unavailable");
            return;
        }

        AiEndpointDescription endpoint = preview.Endpoint;
        PreviewMessage = null;
        PreviewDetails = string.Join(
            "\n",
            AiReadingStrings.Format("Preview.Endpoint", endpoint.Host + endpoint.Path, AiText.Location(endpoint.IsLocal)),
            AiReadingStrings.Format("Preview.Model", endpoint.ModelDisplayName, endpoint.ModelId),
            AiReadingStrings.Format("Preview.Size", AiText.Tokens(preview.EstimatedInputTokens), preview.Segments.Count));
        var text = new StringBuilder();
        foreach (AiPreviewSegment segment in preview.Segments)
        {
            text.Append(segment.Text);
        }

        PreviewText = text.ToString().TrimEnd();
    }

    private void ClosePreview()
    {
        PreviewText = null;
        PreviewDetails = null;
        PreviewMessage = null;
    }
}
