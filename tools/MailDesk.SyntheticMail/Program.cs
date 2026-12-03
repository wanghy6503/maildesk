using MailDesk.SyntheticMail;

// 例：dotnet run --project tools/MailDesk.SyntheticMail -- --profile artifacts/synthetic/10k --messages 10000 --seed 1
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // 讓目前的交易完成、不再排入新的交易，而不是直接結束程序
    e.Cancel = true;
    cancellation.Cancel();
};

return await SyntheticMailCommand.RunAsync(args, Console.Out, Console.Error, cancellation.Token);
