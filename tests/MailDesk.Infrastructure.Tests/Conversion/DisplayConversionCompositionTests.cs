using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Rendering;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Conversion;

/// <summary>
/// 以註冊方法組合台灣繁體顯示：設定服務整個程序一個，清單與內容管線取用它，衍生內容的參照來源與回收的主機服務都已登錄；
/// 沒有呼叫註冊方法時清單與內容管線照常運作、只有原文。
/// </summary>
public sealed class DisplayConversionCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task The_registered_services_share_one_display_conversion_and_the_renderer_converts_with_it()
    {
        var converter = new FakeChineseConverter();
        using IHost host = Build(services =>
        {
            services.AddSingleton<IChineseConverter>(converter);
            services.AddDisplayConversion();
            services.AddDisplayConversion();
            services.AddDerivedContentCache();
        });
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        IDisplayConversion display = services.GetRequiredService<IDisplayConversion>();
        Assert.Same(services.GetRequiredService<DisplayConversionService>(), display);
        Assert.Same(services.GetRequiredService<IMessageRenderer>(), services.GetRequiredService<IMessageTextSource>());
        Assert.Contains(services.GetServices<IContentReferenceSource>(), source => source is DerivedContentReferenceSource);
        Assert.Single(services.GetServices<IHostedService>(), service => service.GetType().Name == "DisplayConversionStartup");
        Assert.Single(services.GetServices<IHostedService>(), service => service.GetType().Name == "DerivedContentMaintenance");

        display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        RenderedMessage rendered = await services.GetRequiredService<IMessageRenderer>().RenderAsync(
            new MessageRenderRequest(new MessageId(1), [new BodyText("1", BodyTextFormat.Html, "<p>软件</p>")], [], RenderingTesting.Context())
            {
                Conversion = display.ModeFor(new AccountId(1)),
            },
            TestContext.Current.CancellationToken);

        Assert.Equal("<p>軟體</p>", rendered.FrameContent);
        Assert.True(rendered.ConversionApplied);

        // 衍生內容在背景寫入；結束前等它完成，暫存目錄才能刪除
        await services.GetRequiredService<DerivedContentCache>().WhenIdleAsync();
    }

    [Fact]
    public async Task Without_the_registration_the_renderer_shows_the_original_text()
    {
        using IHost host = Build(_ => { });
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        RenderedMessage rendered = await services.GetRequiredService<IMessageRenderer>().RenderAsync(
            new MessageRenderRequest(new MessageId(1), [new BodyText("1", BodyTextFormat.Html, "<p>软件</p>")], [], RenderingTesting.Context())
            {
                Conversion = ChineseConversionMode.TaiwanPhrases,
            },
            TestContext.Current.CancellationToken);

        Assert.Null(services.GetService<IDisplayConversion>());
        Assert.Equal("<p>软件</p>", rendered.FrameContent);
        Assert.False(rendered.ConversionAvailable);
    }

    private IHost Build(Action<IServiceCollection> register)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddSingleton<ISettingsStore>(new MemorySettingsStore());
        builder.Services.AddMailboxStorage();
        builder.Services.AddSingleton<IRemoteImageFetcher>(new FakeRemoteImageFetcher());
        register(builder.Services);
        builder.Services.AddMessageRendering();
        return builder.Build();
    }
}
