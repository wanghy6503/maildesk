using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;

namespace MailDesk.Presentation.Ai;

/// <summary>資料外傳總覽的一列：一個功能會把什麼送到哪個端點。</summary>
/// <param name="Action">功能（動作）。</param>
/// <param name="Feature">功能的名稱。</param>
/// <param name="Trigger">觸發方式：手動或背景。</param>
/// <param name="Content">送出的內容。</param>
/// <param name="Endpoint">端點的主機與供應者；尚未設定時說明。</param>
/// <param name="Location">本機或遠端；尚未設定時是破折號。</param>
public sealed record AiDataFlowRow(AiAction Action, string Feature, string Trigger, string Content, string Endpoint, string Location)
{
    public string AutomationName => AiStrings.Format("Data.Flow.Name", Feature, Trigger, Content, Endpoint, Location);
}

/// <summary>已同意的一個遠端供應者：同意的時間與它是否仍然有效，以及「撤回同意」。</summary>
public sealed class AiConsentRowViewModel
{
    internal AiConsentRowViewModel(AiProviderSettings provider, AiConsentRecord consent, TimeProvider time, Action<AiConsentRowViewModel> revoke)
    {
        Provider = provider.Id;
        Name = provider.Name;
        Host = provider.Endpoint?.Host ?? provider.BaseAddress;
        GrantedText = AiStrings.Format("Data.Consent.Granted", AiText.LocalTime(consent.GrantedAt, time));
        IsValid = provider.HasValidConsent;
        StatusText = AiStrings.Get(provider.HasValidConsent ? "Data.Consent.Valid" : "Data.Consent.Lapsed");
        EachSendText = provider.ConfirmEachSend ? AiStrings.Get("Data.Consent.EachSend") : null;
        RevokeName = AiStrings.Format("Data.Consent.RevokeName", Name);
        RevokeCommand = new RelayCommand(() => revoke(this));
    }

    public AiProviderId Provider { get; }

    public string Name { get; }

    public string Host { get; }

    public string GrantedText { get; }

    /// <summary>同意時的來源與金鑰都和現在相同。</summary>
    public bool IsValid { get; }

    /// <summary>「有效」或「已失效：端點或金鑰在同意之後改變了」。</summary>
    public string StatusText { get; }

    /// <summary>設了「每次送出前確認」時的說明。</summary>
    public string? EachSendText { get; }

    public string RevokeName { get; }

    public string AutomationName => AiStrings.Format("Data.Consent.Name", Name, Host, StatusText);

    public IRelayCommand RevokeCommand { get; }
}

/// <summary>
/// 「資料外傳」分頁：每個功能會把什麼送到哪個端點的總覽（功能、觸發方式、送出的內容、端點主機、本機或遠端），
/// 以及已同意的遠端供應者與「撤回同意」。撤回之後，下一次以那個供應者執行會再詢問。
/// </summary>
public sealed class AiDataSharingPageViewModel : AiSettingsPage
{
    public AiDataSharingPageViewModel(AiSettingsServices services, AiSettingsPageContext context)
        : base(services, context)
    {
    }

    public override string Id => AiSettingsPageIds.DataSharing;

    public override string Title { get; } = AiStrings.Get("Page.DataSharing");

    public string Description { get; } = AiStrings.Get("Data.Description");

    public string FlowsHeading { get; } = AiStrings.Get("Data.Flows.Heading");

    public string FlowsName { get; } = AiStrings.Get("Data.Flows.Name");

    public string FeatureColumn { get; } = AiStrings.Get("Data.Flows.Feature");

    public string TriggerColumn { get; } = AiStrings.Get("Data.Flows.Trigger");

    public string ContentColumn { get; } = AiStrings.Get("Data.Flows.Content");

    public string EndpointColumn { get; } = AiStrings.Get("Data.Flows.Endpoint");

    public string LocationColumn { get; } = AiStrings.Get("Data.Flows.Location");

    public string ConsentsHeading { get; } = AiStrings.Get("Data.Consents.Heading");

    public string ConsentsDescription { get; } = AiStrings.Get("Data.Consents.Description");

    public string ConsentsName { get; } = AiStrings.Get("Data.Consents.Name");

    public string RevokeLabel { get; } = AiStrings.Get("Data.Consent.Revoke");

    /// <summary>每個功能的資料流向。</summary>
    public ObservableCollection<AiDataFlowRow> Flows { get; } = [];

    /// <summary>已同意（含已失效）的遠端供應者。</summary>
    public ObservableCollection<AiConsentRowViewModel> Consents { get; } = [];

    /// <summary>沒有任何同意時的說明。</summary>
    public string? ConsentsEmptyText => Consents.Count == 0 ? AiStrings.Get("Data.Consents.Empty") : null;

    /// <summary>
    /// 每個動作送出的內容種類。內容處理類的動作可以作用在單封、整串或選取的文字；撰寫助手送出草稿與指示（回覆時另附來源郵件）；
    /// 「詢問信箱」送出問題與工具取得的郵件資料；自然語言搜尋只送描述；每日簡報只送已有的重點。
    /// </summary>
    public static AiOutboundContent ContentOf(AiAction action) => action switch
    {
        AiAction.Summarize or AiAction.Translate or AiAction.ExtractTodos or AiAction.SuggestReplies => AiOutboundContent.MessageText | AiOutboundContent.Selection,
        AiAction.AskThread => AiOutboundContent.MessageText | AiOutboundContent.Selection | AiOutboundContent.UserText,
        AiAction.Draft => AiOutboundContent.UserText | AiOutboundContent.Draft | AiOutboundContent.MessageText,
        AiAction.Rewrite => AiOutboundContent.Draft | AiOutboundContent.UserText,
        AiAction.SuggestSubject => AiOutboundContent.Draft,
        AiAction.AskMailbox => AiOutboundContent.UserText | AiOutboundContent.MailboxData,
        AiAction.NaturalLanguageSearch => AiOutboundContent.UserText,
        AiAction.SmartTriage => AiOutboundContent.MessageText,
        AiAction.DailyBriefing => AiOutboundContent.Highlights,
        AiAction.CustomAction => AiOutboundContent.UserText | AiOutboundContent.MessageText | AiOutboundContent.Selection | AiOutboundContent.Draft,
        _ => AiOutboundContent.None,
    };

    protected override void Refresh(AiSettings settings)
    {
        Flows.Clear();
        foreach (AiAction action in AiActions.All)
        {
            AiEndpointDescription? endpoint = Services.Gateway.DescribeEndpoint(action);
            Flows.Add(new AiDataFlowRow(
                action,
                AiText.Action(action),
                AiStrings.Get(action == AiAction.SmartTriage ? "Data.Trigger.Background" : "Data.Trigger.Manual"),
                AiText.Content(ContentOf(action)),
                endpoint is null ? AiStrings.Get("Data.Endpoint.NotConfigured") : AiStrings.Format("Data.Endpoint", endpoint.Host, endpoint.ProviderName),
                endpoint is null ? AiStrings.Get("Data.Location.None") : AiText.Location(endpoint.IsLocal)));
        }

        Consents.Clear();
        foreach (AiProviderSettings provider in settings.Providers)
        {
            if (provider.Consent is { } consent && !provider.IsLocal)
            {
                Consents.Add(new AiConsentRowViewModel(provider, consent, Services.Time, Revoke));
            }
        }

        OnPropertyChanged(nameof(ConsentsEmptyText));
    }

    private void Revoke(AiConsentRowViewModel row) => Run(() =>
    {
        Services.Settings.RevokeConsent(row.Provider);
        Message = AiStrings.Format("Data.Consent.Revoked", row.Name);
        Refresh(Current);
    });
}
