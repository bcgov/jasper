#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using PCSSCommon.Models;
using Scv.Api.Models;
using Scv.Core.Helpers;
using Scv.Db.Repositories;
using Scv.Models.Order;

namespace Scv.Api.Services;

public interface IOrderReportingService
{
    Task<OrderSearchResponse> SearchAsync(OrderSearchRequest request, CancellationToken cancellationToken);
    Task<OrderSearchFiltersResponse> GetFiltersAsync(CancellationToken cancellationToken);
}

public sealed class OrderReportingService(
    IOrderQueryRepository repository,
    IJudgeService judgeService,
    ILogger<OrderReportingService> logger) : IOrderReportingService
{
    public async Task<OrderSearchResponse> SearchAsync(OrderSearchRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var criteria = MapCriteria(request);
        var offset = checked((request.Page - 1) * request.PageSize);

        var judgesTask = GetJudgesAsync();
        var page = await repository.SearchAsync(criteria, offset, request.PageSize, request.SortField,
            request.Descending, cancellationToken);
        var judgeNames = BuildJudgeNameLookup(await judgesTask.WaitAsync(cancellationToken));
        var records = page.Records.Select(record => new OrderSearchRow(
            record.OrderId,
            record.PackageNumber,
            record.JudgeId,
            ResolveJudgeName(judgeNames, record.JudgeId, record.PersistedJudgeName),
            record.OrderTypeCode,
            record.PriorityCode,
            record.Status,
            record.SubmitStatus,
            record.Signed,
            ToReportTimestamp(record.ReceivedUtc))).ToArray();

        cancellationToken.ThrowIfCancellationRequested();
        return new OrderSearchResponse(records, page.TotalCount);
    }

    public async Task<OrderSearchFiltersResponse> GetFiltersAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var judgesTask = GetJudgesAsync();
        var assignedJudges = await repository.GetAssignedJudgeOptionsAsync(cancellationToken);
        var judgeNames = BuildJudgeNameLookup(await judgesTask.WaitAsync(cancellationToken));
        var options = assignedJudges.Select(judge => new OrderSearchJudgeOption(judge.JudgeId,
            ResolveJudgeName(judgeNames, judge.JudgeId, judge.PersistedName))).ToArray();

        cancellationToken.ThrowIfCancellationRequested();
        return new OrderSearchFiltersResponse(options);
    }

    internal static OrderSearchCriteria MapCriteria(OrderSearchRequest request)
    {
        var lastDate = request.ReceivedTo ?? request.ReceivedFrom;
        return new OrderSearchCriteria
        {
            OrderId = request.OrderId is { } id ? ObjectId.Parse(id).ToString() : null,
            PackageNumber = request.PackageNumber,
            JudgeId = request.JudgeId,
            OrderTypeCode = request.OrderTypeCode?.ToUpperInvariant(),
            PriorityCode = string.Equals(request.PriorityCode, OrderSearchRequest.NoPriority, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : request.PriorityCode?.ToUpperInvariant(),
            Status = request.Status,
            SubmitStatus = request.SubmitStatus,
            Signed = request.Signed,
            ReceivedFromUtc = request.ReceivedFrom is { } from ? StartOfBcDayUtc(from) : null,
            ReceivedToUtcExclusive = lastDate is { } last ? StartOfBcDayUtc(last.AddDays(1)) : null
        };
    }

    private static DateTime StartOfBcDayUtc(DateOnly date) =>
        new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), BcTimeZone.Instance.BaseUtcOffset).UtcDateTime;

    internal static DateTimeOffset? ToReportTimestamp(DateTime? receivedUtc) => receivedUtc is { } timestamp
        ? new DateTimeOffset(DateTime.SpecifyKind(timestamp, DateTimeKind.Utc))
        : null;

    // Observe PCSS failures even when the database operation ends the request first.
    private async Task<IEnumerable<PersonSearchItem>> GetJudgesAsync()
    {
        try
        {
            return await judgeService.GetJudges();
        }
        catch (Exception exception)
        {
            LogJudgeLookupFailure(exception);
            return [];
        }
    }

    private IReadOnlyDictionary<int, string> BuildJudgeNameLookup(IEnumerable<PersonSearchItem> judges)
    {
        var names = new Dictionary<int, string>();
        try
        {
            foreach (var judge in judges)
            {
                if (!string.IsNullOrWhiteSpace(judge.FullName))
                {
                    names.TryAdd(judge.PersonId, judge.FullName);
                }
            }
        }
        catch (Exception exception)
        {
            LogJudgeLookupFailure(exception);
            names.Clear();
        }

        return names;
    }

    // PCSS exceptions can contain response bodies.
    private void LogJudgeLookupFailure(Exception exception) =>
        logger.LogWarning("Order reporting could not retrieve the judicial listing ({ExceptionType}).", exception.GetType().Name);

    private static string ResolveJudgeName(IReadOnlyDictionary<int, string> judgeNames, int? judgeId, string? persistedName)
    {
        if (judgeId is int id && judgeNames.TryGetValue(id, out var name))
        {
            return name;
        }

        return string.IsNullOrWhiteSpace(persistedName) ? string.Empty : persistedName;
    }
}
