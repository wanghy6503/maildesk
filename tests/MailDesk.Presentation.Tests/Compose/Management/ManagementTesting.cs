using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Compose.Templates;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Tests.Compose.Management;

/// <summary>記憶體中的簽名管理，同時是簽名來源；圖片的複製都記錄下來。</summary>
internal sealed class FakeSignatureLibrary : ISignatureLibrary, ISignatureSource
{
    private long _next = 600;
    private long _nextImage = 9000;

    public event EventHandler? Changed;

    public Dictionary<SignatureId, SignatureDetails> Signatures { get; } = [];

    public Dictionary<long, byte[]> ImageContent { get; } = [];

    public List<(SignatureId Signature, DraftId Draft)> Copies { get; } = [];

    public List<SignatureEdit> Saves { get; } = [];

    public ComposeImageCopyResult CopyResult { get; set; } = new(1, 0, DraftEditable: true);

    public SignatureId Add(string name, string html = "<div>Sig</div>", string text = "Sig", params ComposeImage[] images)
    {
        var id = new SignatureId(++_next);
        Signatures[id] = new SignatureDetails(id, name, """{"type":"doc","content":[{"type":"paragraph"}]}""", html, text, images);
        return id;
    }

    public Task<IReadOnlyList<SignatureSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SignatureSummary>>([.. Signatures.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s => new SignatureSummary(s.Id, s.Name))]);

    public Task<SignatureDetails?> GetAsync(SignatureId signature, CancellationToken cancellationToken = default) => Task.FromResult(Signatures.GetValueOrDefault(signature));

    Task<SignatureContent?> ISignatureSource.GetAsync(SignatureId signature, CancellationToken cancellationToken) =>
        Task.FromResult(Signatures.GetValueOrDefault(signature) is { } details ? new SignatureContent(details.Id, details.Html, details.Text) : null);

    public Task<SignatureId> CreateAsync(SignatureEdit edit, CancellationToken cancellationToken = default)
    {
        Saves.Add(edit);
        var id = new SignatureId(++_next);
        Signatures[id] = Details(id, edit, []);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(id);
    }

    public Task<bool> UpdateAsync(SignatureId signature, SignatureEdit edit, CancellationToken cancellationToken = default)
    {
        Saves.Add(edit);
        if (!Signatures.TryGetValue(signature, out SignatureDetails? existing))
        {
            return Task.FromResult(false);
        }

        Signatures[signature] = Details(signature, edit, existing.Images);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(true);
    }

    public Task<bool> DeleteAsync(SignatureId signature, CancellationToken cancellationToken = default)
    {
        bool removed = Signatures.Remove(signature);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(removed);
    }

    public Task<byte[]?> ReadImageAsync(long image, CancellationToken cancellationToken = default) => Task.FromResult(ImageContent.GetValueOrDefault(image));

    public Task<ComposeImageCopyResult> CopyImagesToDraftAsync(SignatureId signature, DraftId draft, CancellationToken cancellationToken = default)
    {
        Copies.Add((signature, draft));
        return Task.FromResult(CopyResult);
    }

    private SignatureDetails Details(SignatureId id, SignatureEdit edit, IReadOnlyList<ComposeImage> existing)
    {
        List<ComposeImage> images = [.. existing];
        foreach (ComposeImageInput image in edit.NewImages)
        {
            long imageId = ++_nextImage;
            ImageContent[imageId] = image.Content.ToArray();
            images.Add(new ComposeImage(imageId, image.ContentId, image.FileName, image.ContentType, image.Content.Length));
        }

        return new SignatureDetails(id, edit.Name.Trim(), edit.Document, edit.Html, edit.Text, images);
    }
}

/// <summary>記憶體中的範本管理；保存時與真正的實作一樣把 <c>{{名稱}}</c> 轉為變數節點。</summary>
internal sealed class FakeTemplateLibrary : ITemplateLibrary
{
    private long _next = 700;

    public event EventHandler? Changed;

    public Dictionary<TemplateId, TemplateDetails> Templates { get; } = [];

    public List<(TemplateId Template, DraftId Draft)> Copies { get; } = [];

    public List<TemplateEdit> Saves { get; } = [];

    public ComposeImageCopyResult CopyResult { get; set; } = new(1, 0, DraftEditable: true);

    public TemplateId Add(string name, string subject, string document, params ComposeImage[] images)
    {
        var id = new TemplateId(++_next);
        Templates[id] = new TemplateDetails(id, name, subject, TemplateDocument.ParseVariables(document), "<div></div>", string.Empty, images);
        return id;
    }

    public Task<IReadOnlyList<TemplateSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TemplateSummary>>([.. Templates.Values.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(t => new TemplateSummary(t.Id, t.Name, t.Subject))]);

    public Task<TemplateDetails?> GetAsync(TemplateId id, CancellationToken cancellationToken = default) => Task.FromResult(Templates.GetValueOrDefault(id));

    public Task<TemplateId> CreateAsync(TemplateEdit edit, CancellationToken cancellationToken = default)
    {
        Saves.Add(edit);
        var id = new TemplateId(++_next);
        Templates[id] = new TemplateDetails(id, edit.Name.Trim(), edit.Subject, TemplateDocument.ParseVariables(edit.Document), edit.Html, edit.Text, []);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(id);
    }

    public Task<bool> UpdateAsync(TemplateId id, TemplateEdit edit, CancellationToken cancellationToken = default)
    {
        Saves.Add(edit);
        if (!Templates.ContainsKey(id))
        {
            return Task.FromResult(false);
        }

        Templates[id] = new TemplateDetails(id, edit.Name.Trim(), edit.Subject, TemplateDocument.ParseVariables(edit.Document), edit.Html, edit.Text, []);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(true);
    }

    public Task<bool> DeleteAsync(TemplateId id, CancellationToken cancellationToken = default)
    {
        bool removed = Templates.Remove(id);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(removed);
    }

    public Task<byte[]?> ReadImageAsync(long image, CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>([1, 2, 3]);

    public Task<ComposeImageCopyResult> CopyImagesToDraftAsync(TemplateId id, DraftId draft, CancellationToken cancellationToken = default)
    {
        Copies.Add((id, draft));
        return Task.FromResult(CopyResult);
    }
}

/// <summary>記憶體中的身分管理：以規則檢查新增與修改；變動時引發 <see cref="Changed"/>。</summary>
internal sealed class FakeIdentityManager(params IdentityAccount[] accounts) : IIdentityManager
{
    private long _next = 100;

    public event EventHandler? Changed;

    public List<IdentityAccount> Accounts { get; } = [.. accounts];

    public List<(string Action, IdentityEdit? Edit)> Calls { get; } = [];

    public Task<IReadOnlyList<IdentityAccount>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<IdentityAccount>>([.. Accounts]);

    public Task<IdentityChangeResult> AddAsync(AccountId account, IdentityEdit edit, CancellationToken cancellationToken = default)
    {
        Calls.Add(("add", edit));
        int index = Accounts.FindIndex(a => a.Account == account);
        IdentityEdit normalized = IdentityRules.Normalize(edit);
        IdentityChangeStatus status = IdentityRules.Validate(normalized, Accounts[index].Identities, current: null);
        if (status != IdentityChangeStatus.Saved)
        {
            return Task.FromResult(new IdentityChangeResult(status));
        }

        var identity = new SendingIdentity(new IdentityId(++_next), account, normalized.Address, normalized.DisplayName, normalized.ReplyTo, normalized.DefaultSignature, false, Accounts[index].Identities.Count, 1);
        Accounts[index] = Accounts[index] with { Identities = [.. Accounts[index].Identities, identity] };
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(new IdentityChangeResult(IdentityChangeStatus.Saved, identity.Id));
    }

    public Task<IdentityChangeResult> UpdateAsync(IdentityId identity, IdentityEdit edit, CancellationToken cancellationToken = default)
    {
        Calls.Add(("update", edit));
        int index = Accounts.FindIndex(a => a.Identities.Any(i => i.Id == identity));
        SendingIdentity current = Accounts[index].Identities.Single(i => i.Id == identity);
        IdentityEdit normalized = IdentityRules.Normalize(edit);
        IdentityChangeStatus status = IdentityRules.Validate(normalized, Accounts[index].Identities, current);
        if (status != IdentityChangeStatus.Saved)
        {
            return Task.FromResult(new IdentityChangeResult(status));
        }

        SendingIdentity updated = current with { Address = normalized.Address, DisplayName = normalized.DisplayName, ReplyTo = normalized.ReplyTo, DefaultSignature = normalized.DefaultSignature };
        Accounts[index] = Accounts[index] with { Identities = [.. Accounts[index].Identities.Select(i => i.Id == identity ? updated : i)] };
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(new IdentityChangeResult(IdentityChangeStatus.Saved, identity));
    }

    public Task<IdentityChangeResult> DeleteAsync(IdentityId identity, CancellationToken cancellationToken = default)
    {
        Calls.Add(("delete", null));
        int index = Accounts.FindIndex(a => a.Identities.Any(i => i.Id == identity));
        if (index < 0)
        {
            return Task.FromResult(new IdentityChangeResult(IdentityChangeStatus.NotFound));
        }

        if (Accounts[index].Identities.Single(i => i.Id == identity).IsAccountIdentity)
        {
            return Task.FromResult(new IdentityChangeResult(IdentityChangeStatus.AccountIdentityRequired));
        }

        Accounts[index] = Accounts[index] with { Identities = [.. Accounts[index].Identities.Where(i => i.Id != identity)] };
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(new IdentityChangeResult(IdentityChangeStatus.Saved));
    }

    /// <summary>只引發變動的通知（身分在別處改變，例如另一個視窗）。</summary>
    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>直接移除一個身分（模擬在別處刪除）並通知。</summary>
    public void RemoveExternally(IdentityId identity)
    {
        int index = Accounts.FindIndex(a => a.Identities.Any(i => i.Id == identity));
        Accounts[index] = Accounts[index] with { Identities = [.. Accounts[index].Identities.Where(i => i.Id != identity)] };
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
