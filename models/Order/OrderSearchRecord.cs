#nullable enable

namespace Scv.Models.Order;

public sealed record OrderSearchRecord(
    string OrderId,
    int? PackageNumber,
    int? JudgeId,
    string? PersistedJudgeName,
    string? OrderTypeCode,
    string? PriorityCode,
    OrderStatus? Status,
    SubmitStatus? SubmitStatus,
    bool? Signed,
    DateTime? ReceivedUtc,
    DateTime? UpdatedUtc,
    DateTime? ProcessedUtc,
    string? FileNumber,
    string? StyleOfCause,
    string? Location)
{
    public int ReassignmentNotificationsSent { get; init; }
}

public sealed record OrderSearchPage(IReadOnlyList<OrderSearchRecord> Records, int TotalCount);

public sealed record AssignedJudgeOption(int JudgeId, string? PersistedName);
