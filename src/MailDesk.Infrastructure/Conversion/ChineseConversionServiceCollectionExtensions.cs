using MailDesk.Core.Conversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Conversion;

/// <summary>把簡體轉台灣繁體的轉換服務註冊進相依注入容器。</summary>
public static class ChineseConversionServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IChineseConverter"/>（<see cref="OpenCcChineseConverter"/>，整個程序一個；已註冊其他實作時保留它），
    /// 使用應用程式目錄下 <see cref="OpenCcChineseConverter.DirectoryName"/> 子目錄中隨附的 OpenCC。
    /// 註冊本身不載入引擎：第一次以不轉換以外的模式轉換時才載入。
    /// </summary>
    /// <remarks>容器中必須另有日誌。</remarks>
    public static IServiceCollection AddChineseConversion(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IChineseConverter>(provider => new OpenCcChineseConverter(
            Path.Combine(AppContext.BaseDirectory, OpenCcChineseConverter.DirectoryName),
            provider.GetRequiredService<ILogger<OpenCcChineseConverter>>()));
        return services;
    }
}
