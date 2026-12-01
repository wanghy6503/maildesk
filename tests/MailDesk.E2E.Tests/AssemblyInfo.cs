using Xunit.Sdk;
using Xunit.v3;

// 端對端測試使用同一個互動式桌面與輸入焦點，彼此同時執行會互相干擾，因此整個組件依序執行
[assembly: Parallelization(Mode = ParallelMode.None)]
