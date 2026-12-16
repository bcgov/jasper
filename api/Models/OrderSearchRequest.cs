#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Scv.Models.Order;

namespace Scv.Api.Models;

public sealed class OrderSearchRequest
{
    public const string NoPriority = "NoPriority";

    // Reporting presents domain priorities in reverse order, followed by the missing-priority criterion.
    internal static IEnumerable<string> PriorityCodes =>
        Enumerable.Reverse(PriorityTypeDescriptor.PRIORITY_ORDERS).Append(NoPriority);

    public string? OrderId { get; init; }
    public int? PackageNumber { get; init; }
    public int? JudgeId { get; init; }
    public string? OrderTypeCode { get; init; }
    public string? PriorityCode { get; init; }
    public OrderStatus? Status { get; init; }
    public SubmitStatus? SubmitStatus { get; init; }
    public bool? Signed { get; init; }
    public DateOnly? ReceivedFrom { get; init; }

    /// <summary>The last BC calendar day to include. When omitted, a supplied ReceivedFrom selects that day.</summary>
    public DateOnly? ReceivedTo { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 50;
    public OrderSearchSortField SortField { get; init; } = OrderSearchSortField.Received;
    public bool Descending { get; init; } = true;
}
