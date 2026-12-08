namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 所有量測放在同一個不與其他測試平行執行的集合：同時啟動兩個應用程式會互相搶處理器與介面資源，
/// 量到的數字就不代表單獨使用時的情形。
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PerfSerial
{
    public const string Name = "Performance measurements";
}
