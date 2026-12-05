namespace MailDesk.Core.Sending;

/// <summary>一筆寄送（凍結的快照與它的提交、寄件副本狀態）的穩定識別碼。</summary>
public readonly record struct SubmissionId(long Value);

/// <summary>本機排程的穩定識別碼。</summary>
public readonly record struct ScheduleId(long Value);
