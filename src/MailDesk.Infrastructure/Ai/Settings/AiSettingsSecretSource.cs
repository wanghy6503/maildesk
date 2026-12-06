using System.Text.Json;
using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Core.Settings;

namespace MailDesk.Infrastructure.Ai.Settings;

/// <summary>
/// AI 設定參照的機密（供應者的金鑰）。讀取設定檔區段的原始 JSON，找出其中所有看得出來是機密參照的文字，
/// 所以即使區段的內容無法還原成 <see cref="AiSettings"/>（例如被外部修改），它參照的金鑰也不會被當成無主的而刪除。
/// </summary>
public sealed class AiSettingsSecretSource : ISecretReferenceSource
{
    private readonly ISettingsStore _store;

    public AiSettingsSecretSource(ISettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    public Task<IReadOnlySet<SecretId>> ListReferencedSecretsAsync(CancellationToken cancellationToken = default)
    {
        JsonElement section = _store.Read<JsonElement>(AiSettings.SectionName, default);
        var secrets = new HashSet<SecretId>();
        Collect(section, secrets);
        return Task.FromResult<IReadOnlySet<SecretId>>(secrets);
    }

    private static void Collect(JsonElement element, HashSet<SecretId> secrets)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    Collect(property.Value, secrets);
                }

                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    Collect(item, secrets);
                }

                break;
            case JsonValueKind.String:
                if (SecretId.TryParse(element.GetString(), out SecretId id))
                {
                    secrets.Add(id);
                }

                break;
        }
    }
}
