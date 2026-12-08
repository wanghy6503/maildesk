using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Compose;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.CardDav;
using MailDesk.Infrastructure.Contacts.VCard;
using MailDesk.Infrastructure.Dav;

namespace MailDesk.Infrastructure.Contacts.Sync;

/// <summary>
/// CardDAV 的通訊錄供應者：以密碼登入的帳號（HTTP Basic，沿用帳號的使用者名稱與密碼）。探索的起點依序是使用者輸入的網址、
/// 供應者描述的端點、電子郵件網域的服務紀錄與固定探索路徑；之後每一輪從保存的服務網址重新探索，偵測通訊錄的新增與消失。
/// </summary>
/// <remarks>
/// <para>
/// 新增以 <c>&lt;穩定識別&gt;.vcf</c> 為資源名稱、穩定識別為 <c>UID</c>，帶 <c>If-None-Match: *</c>；重送同一個新增時內容與名稱相同，
/// 名稱衝突時讀回比對 <c>UID</c>：是自己先前寫入的（上一次的回應遺失）就當作成功。修改在最後確認的原文上以保留式寫回只改動變更的欄位，
/// 帶 <c>If-Match</c>。寫入成功之後一律讀回：伺服器可能改寫內容，以讀回的為準。
/// </para>
/// <para>
/// 群組寫入時沿用通訊錄的群組形式（能力描述，已依通訊錄中已有的群組決定），沒有時 4.0 用 <c>KIND</c>、3.0 用 Apple 的形式。
/// 顯示名稱是空的時以結構化姓名依介面語言推導後寫入 <c>FN</c>（必要的屬性）。
/// </para>
/// </remarks>
public sealed class CardDavAddressBookProvider : IAddressBookProvider
{
    private readonly DavConnector _connector;
    private readonly CardDavService _service;
    private readonly ISecretStore _secrets;
    private readonly CultureInfo _culture;
    private readonly Encoding _fallback;

    /// <param name="connector">DAV 的探索與連線。</param>
    /// <param name="secrets">帳號的密碼。</param>
    /// <param name="culture">顯示名稱空白時推導名稱的介面語言；沒有時是目前的介面文化。</param>
    /// <param name="fallback">無法解讀的卡片以寬鬆的讀取取得名稱時，沒有 BOM 又不是 UTF-8 的編碼；沒有時是 UTF-8。</param>
    public CardDavAddressBookProvider(DavConnector connector, ISecretStore secrets, CultureInfo? culture = null, Encoding? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(secrets);
        _connector = connector;
        _service = new CardDavService(connector);
        _secrets = secrets;
        _culture = culture ?? CultureInfo.CurrentUICulture;
        _fallback = fallback ?? Encoding.UTF8;
    }

    public AddressBookSource Source => AddressBookSource.CardDav;

    public bool Supports(ContactSyncAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account.Connection.Incoming.Authentication == AuthenticationMethod.Password;
    }

    public async Task<ContactServiceDiscovery> DiscoverAsync(ContactSyncAccount account, ContactSyncEnableRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Url is { } url && !(url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps))
        {
            throw new ContactSyncException(ContactSyncFailure.HttpsRequired);
        }

        Uri? start = request.Url ?? MailProviders.FindByDomain(account.Domain)?.ContactsServer;
        DavDiscovery discovery = await Dav(() => _connector.DiscoverAsync(
            new DavDiscoveryRequest(DavServiceKind.CardDav, start, account.Domain.Length > 0 ? account.Domain : null)
            {
                CollectionProperties = CardDavAddressBook.Properties,
                ConfirmedHost = request.ConfirmedHost,
            },
            Authentication(account),
            Trusted(account),
            cancellationToken)).ConfigureAwait(false);
        return new ContactServiceDiscovery(discovery.Start, [.. discovery.Collections.Select(CardDavAddressBook.From).Select(ToRemote)]);
    }

    public Task<IAddressBookSession> OpenAsync(ContactSyncAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        Uri service = account.Settings.ServiceUrl ?? throw new ContactSyncException(ContactSyncFailure.ServiceNotFound);
        DavAuthentication authentication = Authentication(account);
        IReadOnlyCollection<string> trusted = Trusted(account);
        CardDavClient client;
        try
        {
            client = _service.Open(service, authentication, trusted);
        }
        catch (DavException ex)
        {
            throw Map(ex);
        }

        return Task.FromResult<IAddressBookSession>(new Session(this, client, service, authentication, trusted));
    }

    public ParsedRemoteItem Parse(string id, string? content)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (content is not null && VCardDocument.Parse(content) is { Document: { } document })
        {
            VCardContact read = VCardContacts.Read(document);
            return new ParsedRemoteItem(Format(document.Version), read.Card)
            {
                Uid = read.Uid,
                IsGroup = read.IsGroup,
                GroupForm = read.GroupForm switch
                {
                    VCardGroupForm.Kind => ContactGroupForm.VCardKind,
                    VCardGroupForm.AddressBookServer => ContactGroupForm.AddressBookServer,
                    _ => null,
                },
                MemberUids = read.MemberUids,
            };
        }

        return new ParsedRemoteItem(ContactRawFormat.VCard30, new ContactCard { DisplayName = LenientName(content) ?? LastSegment(id) }) { Readable = false };
    }

    /// <summary>無法解讀的卡片以匯入使用的較寬鬆讀取（<see cref="VCardReader"/>）取得名稱（顯示名稱，沒有時是第一個位址）。</summary>
    private string? LenientName(string? content)
    {
        if (content is null)
        {
            return null;
        }

        IReadOnlyList<ContactFields> cards = VCardReader.Read(Encoding.UTF8.GetBytes(content), _fallback);
        return cards.Count == 0 ? null
            : cards[0].DisplayName.Length > 0 ? cards[0].DisplayName
            : cards[0].EmailAddresses.Count > 0 ? cards[0].EmailAddresses[0] : null;
    }

    /// <summary>網址的最後一段（解碼、去掉 <c>.vcf</c>）。</summary>
    private static string LastSegment(string id)
    {
        string path = Uri.TryCreate(id, UriKind.Absolute, out Uri? uri) ? uri.AbsolutePath : id;
        string segment = Uri.UnescapeDataString(path.TrimEnd('/').Split('/')[^1]);
        return segment.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase) ? segment[..^4] : segment;
    }

    private static ContactRawFormat Format(VCardVersion version) => version switch
    {
        VCardVersion.Version21 => ContactRawFormat.VCard21,
        VCardVersion.Version40 => ContactRawFormat.VCard40,
        _ => ContactRawFormat.VCard30,
    };

    private static RemoteAddressBook ToRemote(CardDavAddressBook book) => new(
        book.Href.AbsoluteUri,
        string.IsNullOrWhiteSpace(book.DisplayName) ? LastSegment(book.Href.AbsoluteUri) : book.DisplayName.Trim(),
        book.Description?.Trim() ?? string.Empty,
        new AddressBookCapabilities
        {
            CanWrite = !book.ReadOnly,
            Groups = book.VCardVersion == "4.0" ? ContactGroupForm.VCardKind : ContactGroupForm.AddressBookServer,
            NewCardVersion = book.VCardVersion,
            IncrementalSync = book.SupportsSyncCollection,
        });

    /// <summary>帳號的使用者名稱與密碼（收信伺服器的）。</summary>
    private DavAuthentication Authentication(ContactSyncAccount account)
    {
        ServerSettings incoming = account.Connection.Incoming;
        if (incoming.Authentication != AuthenticationMethod.Password || _secrets.Read(incoming.Secret) is not SecretFound password)
        {
            throw new ContactSyncException(ContactSyncFailure.AccountUnusable);
        }

        try
        {
            return DavAuthentication.Basic(incoming.UserName, password.Value);
        }
        catch (ArgumentException ex)
        {
            throw new ContactSyncException(ContactSyncFailure.AccountUnusable, ex);
        }
    }

    /// <summary>帳號放行的憑證指紋（收信與寄信伺服器的）。</summary>
    private static string[] Trusted(ContactSyncAccount account) =>
        [.. new[] { account.Connection.Incoming.PinnedCertificate, account.Connection.Outgoing.PinnedCertificate }.OfType<string>().Distinct(StringComparer.Ordinal)];

    private static async Task<T> Dav<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (DavException ex)
        {
            throw Map(ex);
        }
    }

    /// <summary>DAV 的失敗對應到同步的原因。</summary>
    internal static ContactSyncException Map(DavException ex, bool collection = false) =>
        new(
            ex.Failure switch
            {
                DavFailure.HttpsRequired => ContactSyncFailure.HttpsRequired,
                DavFailure.OutsideOrigin => ContactSyncFailure.OutsideOrigin,
                DavFailure.CertificateUntrusted => ContactSyncFailure.CertificateUntrusted,
                DavFailure.Network => ContactSyncFailure.Unreachable,
                DavFailure.CredentialRejected => ContactSyncFailure.CredentialRejected,
                DavFailure.Forbidden => ContactSyncFailure.Forbidden,
                DavFailure.ServerUnavailable => ContactSyncFailure.ServerUnavailable,
                DavFailure.NotFound or DavFailure.ServiceNotFound => ContactSyncFailure.ServiceNotFound,
                DavFailure.HostConfirmationRequired => ContactSyncFailure.HostConfirmationRequired,
                _ => ContactSyncFailure.InvalidResponse,
            },
            ex)
        {
            StatusCode = ex.StatusCode,
            RetryAfter = ex.RetryAfter,
            Host = ex.Host,
            AddressBookGone = collection && ex.Failure == DavFailure.NotFound,
        };

    private static RemoteResult Result(DavResourceResult result, RemoteItem? item = null) => new(result.Outcome switch
    {
        DavResourceOutcome.Succeeded or DavResourceOutcome.TooLarge => RemoteOutcome.Succeeded,
        DavResourceOutcome.VersionConflict => RemoteOutcome.VersionConflict,
        DavResourceOutcome.NotFound => RemoteOutcome.NotFound,
        DavResourceOutcome.Rejected => RemoteOutcome.Rejected,
        DavResourceOutcome.CredentialRejected => RemoteOutcome.CredentialRejected,
        _ => RemoteOutcome.Transient,
    })
    {
        Item = item,
        StatusCode = result.StatusCode,
        Condition = result.Condition,
        RetryAfter = result.RetryAfter,
        Failure = result.Outcome switch
        {
            DavResourceOutcome.CredentialRejected => ContactSyncFailure.CredentialRejected,
            DavResourceOutcome.Transient => result.StatusCode is null ? ContactSyncFailure.Unreachable : ContactSyncFailure.ServerUnavailable,
            _ => ContactSyncFailure.None,
        },
    };

    /// <summary>以穩定識別（UUID）的位元組填入：新卡片的 <c>UID</c> 因此就是穩定識別，重送時內容相同。</summary>
    private static RandomFill FillFrom(string clientKey)
    {
        Guid key = Guid.Parse(clientKey);
        return buffer => key.TryWriteBytes(buffer, bigEndian: true, out _);
    }

    private sealed class Session(CardDavAddressBookProvider provider, CardDavClient client, Uri service, DavAuthentication authentication, IReadOnlyCollection<string> trusted)
        : IAddressBookSession
    {
        public async Task<IReadOnlyList<RemoteAddressBook>> ListAddressBooksAsync(CancellationToken cancellationToken)
        {
            DavDiscovery discovery = await Dav(() => provider._connector.DiscoverAsync(
                new DavDiscoveryRequest(DavServiceKind.CardDav, service, null) { CollectionProperties = CardDavAddressBook.Properties },
                authentication,
                trusted,
                cancellationToken)).ConfigureAwait(false);
            return [.. discovery.Collections.Select(CardDavAddressBook.From).Select(ToRemote)];
        }

        public async Task<RemoteChanges> GetChangesAsync(RemoteAddressBookState book, IReadOnlyDictionary<string, string> knownVersions, CancellationToken cancellationToken)
        {
            Dictionary<Uri, string> known = knownVersions.ToDictionary(pair => new Uri(pair.Key), pair => pair.Value);
            DavChanges changes;
            try
            {
                changes = await client.GetChangesAsync(new DavCollectionState(new Uri(book.Id), book.SyncToken, book.CTag, book.Capabilities.IncrementalSync), known, cancellationToken).ConfigureAwait(false);
            }
            catch (DavException ex)
            {
                throw Map(ex, collection: true);
            }

            return new RemoteChanges(
                [.. changes.Changed.Select(member => new RemoteMember(member.Href.AbsoluteUri, member.ETag))],
                [.. changes.Removed.Select(href => href.AbsoluteUri)],
                changes.SyncToken,
                changes.CTag)
            {
                IncrementalSync = changes.SyncCollectionSupported,
            };
        }

        public async IAsyncEnumerable<IReadOnlyList<RemoteItem>> FetchAsync(RemoteAddressBookState book, IReadOnlyList<string> ids, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            IAsyncEnumerator<IReadOnlyList<DavFetchedResource>> batches = client.FetchAsync(new Uri(book.Id), [.. ids.Select(id => new Uri(id))], cancellationToken).GetAsyncEnumerator(cancellationToken);
            try
            {
                while (true)
                {
                    IReadOnlyList<DavFetchedResource> batch;
                    try
                    {
                        if (!await batches.MoveNextAsync().ConfigureAwait(false))
                        {
                            yield break;
                        }

                        batch = batches.Current;
                    }
                    catch (DavException ex)
                    {
                        throw Map(ex, collection: true);
                    }

                    yield return [.. batch.Select(resource => new RemoteItem(
                        resource.Href.AbsoluteUri,
                        resource.Status switch
                        {
                            DavFetchStatus.Fetched => RemoteItemStatus.Fetched,
                            DavFetchStatus.TooLarge => RemoteItemStatus.TooLarge,
                            _ => RemoteItemStatus.Missing,
                        },
                        resource.ETag,
                        resource.Content))];
                }
            }
            finally
            {
                await batches.DisposeAsync().ConfigureAwait(false);
            }
        }

        public async Task<RemoteResult> GetAsync(RemoteAddressBookState book, string id, CancellationToken cancellationToken)
        {
            DavResourceResult read = await Dav(() => client.GetAsync(new Uri(id), cancellationToken)).ConfigureAwait(false);
            return Result(read, read.Outcome switch
            {
                DavResourceOutcome.Succeeded => new RemoteItem(read.Href.AbsoluteUri, RemoteItemStatus.Fetched, read.ETag, read.Content),
                DavResourceOutcome.TooLarge => new RemoteItem(read.Href.AbsoluteUri, RemoteItemStatus.TooLarge, read.ETag, null),
                _ => null,
            });
        }

        public async Task<RemoteResult> ApplyAsync(RemoteAddressBookState book, ContactIntent intent, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(book);
            ArgumentNullException.ThrowIfNull(intent);
            VCardVersion version = book.Capabilities.NewCardVersion == "4.0" ? VCardVersion.Version40 : VCardVersion.Version30;
            switch (intent)
            {
                case CreateContactIntent create:
                    return await CreateAsync(book, create.ClientKey, VCardContacts.Create(Named(create.Card), version, FillFrom(create.ClientKey)), cancellationToken).ConfigureAwait(false);
                case CreateGroupIntent group:
                    VCardGroupForm form = book.Capabilities.Groups switch
                    {
                        ContactGroupForm.VCardKind => VCardGroupForm.Kind,
                        ContactGroupForm.AddressBookServer => VCardGroupForm.AddressBookServer,
                        _ => version == VCardVersion.Version40 ? VCardGroupForm.Kind : VCardGroupForm.AddressBookServer,
                    };
                    return await CreateAsync(book, group.ClientKey, VCardGroups.Create(group.Name, group.MemberUids, form, version, FillFrom(group.ClientKey)), cancellationToken).ConfigureAwait(false);
                case UpdateContactIntent update:
                    return await UpdateAsync(update.Target, document => VCardContacts.Apply(document, update.Before, Named(update.After)), cancellationToken).ConfigureAwait(false);
                case RenameGroupIntent rename:
                    return await UpdateAsync(rename.Target, document => VCardGroups.Rename(document, rename.Name), cancellationToken).ConfigureAwait(false);
                case ChangeGroupMembersIntent members:
                    return await UpdateAsync(members.Target, document => VCardGroups.RemoveMembers(VCardGroups.AddMembers(document, members.Add), members.Remove), cancellationToken).ConfigureAwait(false);
                case DeleteContactIntent delete:
                    return await DeleteAsync(delete.Target, cancellationToken).ConfigureAwait(false);
                case DeleteGroupIntent delete:
                    return await DeleteAsync(delete.Target, cancellationToken).ConfigureAwait(false);
                default:
                    throw new ArgumentException("The intent is not supported by CardDAV.", nameof(intent));
            }
        }

        public ValueTask DisposeAsync()
        {
            client.Dispose();
            return ValueTask.CompletedTask;
        }

        /// <summary>顯示名稱是空的時以結構化姓名（再沒有時暱稱、公司、位址）推導：<c>FN</c> 是必要的屬性。</summary>
        private ContactCard Named(ContactCard card) =>
            card.DisplayName.Trim().Length > 0 ? card : card with { DisplayName = card.ResolveDisplayName(provider._culture) };

        private async Task<RemoteResult> CreateAsync(RemoteAddressBookState book, string clientKey, VCardDocument document, CancellationToken cancellationToken)
        {
            string text = document.ToText();
            DavResourceResult created = await Dav(() => client.CreateAsync(new Uri(book.Id), clientKey + ".vcf", text, cancellationToken)).ConfigureAwait(false);
            if (created.Outcome == DavResourceOutcome.VersionConflict)
            {
                // 同名的資源已存在：是自己先前寫入的（上一次的回應遺失）時當作成功，否則是名稱衝突
                RemoteResult existing = await GetAsync(book, created.Href.AbsoluteUri, cancellationToken).ConfigureAwait(false);
                return existing is { Outcome: RemoteOutcome.Succeeded, Item: { } item }
                    && string.Equals(provider.Parse(item.Id, item.Content).Uid, clientKey, StringComparison.OrdinalIgnoreCase)
                    ? existing
                    : Result(created);
            }

            return created.Outcome == DavResourceOutcome.Succeeded ? await ReadBackAsync(created, text, cancellationToken).ConfigureAwait(false) : Result(created);
        }

        private async Task<RemoteResult> UpdateAsync(RemoteVersion target, Func<VCardDocument, VCardDocument> change, CancellationToken cancellationToken)
        {
            if (target.Version is null)
            {
                // 沒有可以當作條件的版本：當作版本衝突，讀回之後以讀到的版本再送一次
                return RemoteResult.Of(RemoteOutcome.VersionConflict);
            }

            if (target.Raw is null || VCardDocument.Parse(target.Raw) is not { Document: { SupportsWriteBack: true } document })
            {
                return RemoteResult.Of(RemoteOutcome.Rejected);
            }

            string text = change(document).ToText();
            DavResourceResult updated = await Dav(() => client.UpdateAsync(new Uri(target.Id), target.Version, text, cancellationToken)).ConfigureAwait(false);
            return updated.Outcome == DavResourceOutcome.Succeeded ? await ReadBackAsync(updated, text, cancellationToken).ConfigureAwait(false) : Result(updated);
        }

        private async Task<RemoteResult> DeleteAsync(RemoteVersion target, CancellationToken cancellationToken)
        {
            if (target.Version is null)
            {
                return RemoteResult.Of(RemoteOutcome.VersionConflict);
            }

            return Result(await Dav(() => client.DeleteAsync(new Uri(target.Id), target.Version, cancellationToken)).ConfigureAwait(false));
        }

        /// <summary>寫入成功之後讀回伺服器的版本；讀回失敗時以寫入的內容與回應的 ETag（沒有可用的 ETag 時沒有版本，下一輪同步會重新讀取）。</summary>
        private async Task<RemoteResult> ReadBackAsync(DavResourceResult written, string text, CancellationToken cancellationToken)
        {
            RemoteResult read = await GetAsync(new RemoteAddressBookState(written.Href.AbsoluteUri, null, null, AddressBookCapabilities.ThisComputer), written.Href.AbsoluteUri, cancellationToken).ConfigureAwait(false);
            return read is { Outcome: RemoteOutcome.Succeeded, Item.Status: RemoteItemStatus.Fetched }
                ? read with { StatusCode = written.StatusCode }
                : Result(written, new RemoteItem(written.Href.AbsoluteUri, RemoteItemStatus.Fetched, written.NeedsReadBack ? null : written.ETag, text));
        }
    }
}
