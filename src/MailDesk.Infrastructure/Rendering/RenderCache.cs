using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MailDesk.Core.Reading;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 衍生內容的記憶體快取（最近使用的 <see cref="Capacity"/> 封），不寫入磁碟。鍵涵蓋所有影響結果的輸入：
/// 管線版本、郵件、內文部分的內容雜湊、內嵌部分的狀態（下載完成後結果不同）、顯示設定、遠端內容的放行狀態、是否截斷與介面語言。
/// 可以由多個執行緒同時使用。
/// </summary>
internal sealed class RenderCache
{
    public const int Capacity = 100;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, RenderedMessage Value)>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, RenderedMessage Value)> _recent = new();

    /// <summary>產生請求的快取鍵。</summary>
    public static string KeyFor(MessageRenderRequest request, int pipelineVersion, CultureInfo culture)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        MessageRenderContext context = request.Context;
        bool remoteAllowed = context.RemoteContentAllowed && !context.HasJunkPlacement;
        Append(hash, string.Create(
            CultureInfo.InvariantCulture,
            $"v{pipelineVersion}|m{request.Message.Value}|u{request.Untruncated}|c{context.ColorScheme}|o{context.ShowOriginalColors}|r{remoteAllowed}|l{culture.Name}"));
        foreach (BodyText body in request.Bodies)
        {
            Append(hash, body.Section);
            Append(hash, body.Format.ToString());
            Append(hash, body.Text);
        }

        foreach (InlinePartInfo part in request.InlineParts)
        {
            Append(hash, string.Create(
                CultureInfo.InvariantCulture,
                $"{part.Section}|{part.ContentId}|{part.ContentType}|{part.Size}|{part.IsDownloaded}"));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public bool TryGet(string key, out RenderedMessage? value)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out LinkedListNode<(string, RenderedMessage)>? node))
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
                value = node.Value.Item2;
                return true;
            }
        }

        value = null;
        return false;
    }

    public void Add(string key, RenderedMessage value)
    {
        lock (_lock)
        {
            if (_entries.Remove(key, out LinkedListNode<(string, RenderedMessage)>? existing))
            {
                _recent.Remove(existing);
            }

            _entries[key] = _recent.AddFirst((key, value));
            while (_entries.Count > Capacity)
            {
                LinkedListNode<(string Key, RenderedMessage Value)> oldest = _recent.Last!;
                _recent.RemoveLast();
                _entries.Remove(oldest.Value.Key);
            }
        }
    }

    /// <summary>
    /// 以長度為前綴加入一段文字（直接加入 UTF-16 的位元組，不必複製；快取只在這個程序中使用），不同的切分方式不會得到相同的雜湊。
    /// </summary>
    private static void Append(IncrementalHash hash, string? text)
    {
        ReadOnlySpan<char> characters = text ?? string.Empty;
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, characters.Length);
        hash.AppendData(length);
        hash.AppendData(MemoryMarshal.AsBytes(characters));
    }
}
