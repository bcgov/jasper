#nullable enable

namespace Scv.Models.Order;

public sealed record OrderSearchCriteria
{
    public string? OrderId { get; init; }
    public int? PackageNumber { get; init; }
    public int? JudgeId { get; init; }
    public string? OrderTypeCode { get; init; }

    /// <summary>
    /// Null omits the filter. An empty string selects orders with no priority.
    /// </summary>
    public string? PriorityCode { get; init; }

    public OrderStatus? Status { get; init; }
    public SubmitStatus? SubmitStatus { get; init; }
    public bool? Signed { get; init; }
    public DateTime? ReceivedFromUtc { get; init; }
    public DateTime? ReceivedToUtcExclusive { get; init; }
}

public enum OrderSearchSortField
{
    Received,
    OrderId,
    PackageNumber,
    Status,
    SubmitStatus,
    Signed,
    OrderType,
    Priority
}
