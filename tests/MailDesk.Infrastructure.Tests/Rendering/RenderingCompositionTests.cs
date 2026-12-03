using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>以註冊方法與主機組合內容管線：整個程序一個渲染服務，讀取已下載部分的服務由郵件儲存提供，遠端圖片的代取由外部註冊。</summary>
public sealed class RenderingCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task The_registered_renderer_is_a_single_instance_backed_by_the_mail_storage()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddSingleton<IRemoteImageFetcher>(new FakeRemoteImageFetcher());
        builder.Services.AddMessageRendering();
        builder.Services.AddMessageRendering();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        IMessageRenderer renderer = services.GetRequiredService<IMessageRenderer>();
        Assert.IsType<MessageRenderer>(renderer);
        Assert.Same(renderer, services.GetRequiredService<IMessageRenderer>());
        Assert.IsType<MessagePartContent>(services.GetRequiredService<IMessagePartContent>());

        RenderedMessage rendered = await renderer.RenderAsync(
            new MessageRenderRequest(
                new MessageId(1),
                [new BodyText("1", BodyTextFormat.Html, "<p>hello</p><img src=\"cid:x\">")],
                [new InlinePartInfo("2", "<x>", "image/png", 10, IsDownloaded: true)],
                RenderingTesting.Context()),
            TestContext.Current.CancellationToken);
        Assert.Equal(["2"], rendered.PendingInlineSections);
    }

    [Fact]
    public void An_existing_part_content_registration_is_kept()
    {
        var services = new ServiceCollection();
        var existing = new FakePartContent();
        services.AddSingleton<IMessagePartContent>(existing);

        services.AddMessageRendering();

        Assert.Same(existing, services.BuildServiceProvider().GetRequiredService<IMessagePartContent>());
    }
}
