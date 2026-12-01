using MailDesk.WebView.Tests.Harness;
using Xunit.Sdk;
using Xunit.v3;

// 所有測試共用同一組 WebView2 執行個體與同一個本機假伺服器，依序執行才能把每個請求歸給正確的測試
[assembly: Parallelization(Mode = ParallelMode.None)]
[assembly: AssemblyFixture(typeof(WebViewTestRun))]
