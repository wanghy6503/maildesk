using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 附件預覽的文字解碼：字元集取自郵件儲存記錄的 MIME 部分，解碼使用與內文相同的 <see cref="BodyTextDecoder"/>。
/// 沒有郵件儲存（以範例資料啟動）時一律沒有宣告的字元集。執行緒安全。
/// </summary>
public sealed class AttachmentTextReader : IAttachmentTextReader
{
    private readonly BodyTextDecoder _decoder;
    private readonly IStorageReader? _reader;

    /// <param name="decoder">內文的字元集解碼。</param>
    /// <param name="reader">郵件儲存；沒有時為 <see langword="null"/>。</param>
    public AttachmentTextReader(BodyTextDecoder decoder, IStorageReader? reader)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        _decoder = decoder;
        _reader = reader;
    }

    /// <inheritdoc/>
    public async Task<string?> GetDeclaredCharsetAsync(MessageId message, string section, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(section);

        // 開啟的郵件檔以負數為識別碼，不在信箱中；不能拿它去查信箱中別的郵件
        if (_reader is null || message.Value <= 0)
        {
            return null;
        }

        return await _reader.ReadAsync(
            (connection, transaction) => connection.QueryFirstOrDefault<string?>(
                "SELECT charset FROM message_part WHERE message_id = @message AND section = @section",
                new { message = message.Value, section },
                transaction),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public string Decode(ReadOnlySpan<byte> content, string? declaredCharset, MessageId message, string section) =>
        _decoder.Decode(content, declaredCharset, message, section).Text;
}

/// <summary>把附件預覽的文字解碼註冊進相依注入容器。</summary>
public static class AttachmentTextServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IAttachmentTextReader"/>（已註冊其他實作時保留它）。容器中有郵件儲存時以它查詢宣告的字元集。
    /// </summary>
    public static IServiceCollection AddAttachmentText(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAttachmentTextReader>(provider => new AttachmentTextReader(
            provider.GetService<BodyTextDecoder>() ?? new BodyTextDecoder(provider.GetRequiredService<ILogger<BodyTextDecoder>>()),
            provider.GetService<IStorageReader>()));
        return services;
    }
}
