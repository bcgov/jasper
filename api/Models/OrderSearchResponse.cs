#nullable enable

using System;
using System.Collections.Generic;
using Scv.Models.Order;

namespace Scv.Api.Models;

public sealed record OrderSearchResponse(IReadOnlyList<OrderSearchRow> Records, int TotalCount);

public sealed record OrderSearchRow(
    string OrderId,
    int? PackageNumber,
    int? JudgeId,
    string JudgeName,
    string? OrderTypeCode,
    string? PriorityCode,
    OrderStatus? Status,
    SubmitStatus? SubmitStatus,
    bool? Signed,
    DateTimeOffset? ReceivedUtc);

public sealed record OrderSearchFiltersResponse(IReadOnlyList<OrderSearchJudgeOption> AssignedJudges);

public sealed record OrderSearchJudgeOption(int JudgeId, string DisplayName);
