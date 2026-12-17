#nullable enable

using System;
using System.Collections.Generic;
using Newtonsoft.Json;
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

public sealed record OrderAdminDetailsResponse(
    string OrderId,
    int? PackageNumber,
    int? JudgeId,
    string JudgeName,
    string? OrderTypeCode,
    string? PriorityCode,
    OrderStatus? Status,
    SubmitStatus? SubmitStatus,
    bool? Signed,
    DateTimeOffset? ReceivedUtc,
    DateTimeOffset? UpdatedUtc,
    DateTimeOffset? ProcessedUtc,
    string? FileNumber,
    string? StyleOfCause,
    string? Location)
{
    /// <summary>BC calendar days until automatic reassignment eligibility; zero if reached, null if not applicable or unknown.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Include)]
    public int? AutomaticReassignmentDaysRemaining { get; init; }
}

public sealed record OrderSearchJudgesResponse(IReadOnlyList<OrderSearchJudgeOption> AssignedJudges);

public sealed record OrderSearchJudgeOption(int JudgeId, string DisplayName);
