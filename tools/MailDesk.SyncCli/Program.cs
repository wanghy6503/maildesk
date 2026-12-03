using MailDesk.SyncCli;

// 例：dotnet run --project tools/MailDesk.SyncCli -- --profile artifacts/cli/profile sync user@example.com --until-idle
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // 讓同步停止新的步驟、連線登出、已排入的寫入完成，而不是直接結束程序
    e.Cancel = true;
    cancellation.Cancel();
};

return await SyncCliApp.RunAsync(args, Console.In, Console.Out, Console.Error, cancellationToken: cancellation.Token);
