#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CsvHelper;
using MapsterMapper;
using Microsoft.Extensions.Configuration;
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
    Task<OrderAdminDetailsResponse?> GetOrderDetailsAsync(string orderId, CancellationToken cancellationToken);
    Task<OrderSearchResponse> SearchAsync(OrderSearchRequest request, CancellationToken cancellationToken);
    Task<Stream> ExportAsync(OrderSearchRequest request, CancellationToken cancellationToken);
    Task<OrderSearchJudgesResponse> GetSearchJudgesAsync(CancellationToken cancellationToken);
}

public sealed class OrderReportingService(
    IOrderQueryRepository repository,
    IJudgeService judgeService,
    IMapper mapper,
    ILogger<OrderReportingService> logger,
    IConfiguration configuration) : IOrderReportingService
{
    private const string FormulaTriggers = "=+-@\t\r\n";
    private const char FormulaEscape = '\'';
    private static readonly CsvWriterOptions ExportOptions = new()
    {
        Separator = ',',
        NewLine = "\r\n",
        FormatProvider = CultureInfo.InvariantCulture,
        WriteByteOrderMark = true,
        Injection = CsvInjection.Escape,
        InjectionCharacters = FormulaTriggers,
        InjectionEscape = FormulaEscape
    };

    public async Task<OrderAdminDetailsResponse?> GetOrderDetailsAsync(string orderId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var record = await repository.GetByIdAsync(ObjectId.Parse(orderId).ToString(), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (record is null)
        {
            return null;
        }

        var judgeNames = BuildJudgeNameLookup(await GetJudgesAsync().WaitAsync(cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        var judgeName = ResolveJudgeName(judgeNames, record.JudgeId, record.PersistedJudgeName);
        return mapper.Map<OrderAdminDetailsResponse>(record) with
        {
            JudgeName = judgeName,
            AutomaticReassignmentDaysRemaining = GetAutomaticReassignmentDaysRemaining(record, BcTimeZone.Today)
        };
    }

    internal int? GetAutomaticReassignmentDaysRemaining(OrderSearchRecord record, DateTime today)
    {
        if (record.Status != OrderStatus.Pending || record.SubmitStatus != SubmitStatus.Pending
            || record.ReceivedUtc is not { } received)
        {
            return null;
        }

        var thresholdValue = configuration["ORDER_REASSIGNMENT_THRESHOLD_DAYS"];
        var maximumValue = configuration["ORDER_MAX_REASSIGNMENT_NOTIFICATIONS"];
        if (string.IsNullOrEmpty(thresholdValue) || string.IsNullOrEmpty(maximumValue))
        {
            return null;
        }

        var thresholdDays = int.TryParse(thresholdValue, out var threshold)
            ? threshold : 10;
        var maxNotifications = int.TryParse(maximumValue, out var maximum)
            ? maximum : 1;
        if (record.ReassignmentNotificationsSent >= maxNotifications)
        {
            return null;
        }

        // Like OrderReminderJob, compare the stored Ent_Dtm date without converting it to BC time.
        var remainingDays = (long)thresholdDays - (today - received.Date).Days;
        if (remainingDays > int.MaxValue)
        {
            logger.LogWarning("Automatic reassignment days remaining for order {OrderId} exceeds the reporting range.", record.OrderId);
            return null;
        }

        return (int)Math.Max(0, remainingDays);
    }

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

    public async Task<Stream> ExportAsync(OrderSearchRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var criteria = MapCriteria(request);
        var judgesTask = GetJudgesAsync();
        var stream = new MemoryStream();
        try
        {
            await using (var csv = CsvWriter.Create(stream, ExportOptions, leaveOpen: true))
            {
                csv.WriteHeader("ID", "Package #", "Type", "Priority", "Status", "Submit Status", "Signed",
                    "Received Date/Time", "Updated Date/Time", "Processed Date/Time", "Judge Assigned To",
                    "File Number", "Style of Cause", "Location");

                await using var orders = repository.ExportAsync(criteria, cancellationToken).GetAsyncEnumerator(cancellationToken);
                var hasRecord = await orders.MoveNextAsync();
                var judgeNames = BuildJudgeNameLookup(await judgesTask.WaitAsync(cancellationToken));
                while (hasRecord)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var record = orders.Current;
                    var judgeName = ResolveJudgeName(judgeNames, record.JudgeId, record.PersistedJudgeName);
                    WriteCsvRecord(csv, record, judgeName);
                    await csv.EndRecordAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    hasRecord = await orders.MoveNextAsync();
                }

                await csv.FlushAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            stream.Position = 0;
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    private static void WriteCsvRecord(CsvWriter csv, OrderSearchRecord record, string judgeName)
    {
        var orderType = CourtListTypeDescriptor.ReportingTypes.FirstOrDefault(type => type.Code == record.OrderTypeCode);
        var priorityDescription = PriorityTypeDescriptor.Describe(record.PriorityCode ?? string.Empty);

        WriteCsvText(csv, record.OrderId);
        csv.WriteField<int>(record.PackageNumber);
        WriteCsvText(csv, orderType.Description ?? record.OrderTypeCode);
        WriteCsvText(csv, priorityDescription.Length > 0 ? priorityDescription : record.PriorityCode);
        WriteCsvStatus(csv, record.Status);
        WriteCsvStatus(csv, record.SubmitStatus);
        csv.WriteField((object?)record.Signed);
        WriteCsvTimestamp(csv, record.ReceivedUtc);
        WriteCsvTimestamp(csv, record.UpdatedUtc);
        WriteCsvTimestamp(csv, record.ProcessedUtc);
        WriteCsvText(csv, judgeName);
        WriteCsvText(csv, record.FileNumber);
        WriteCsvText(csv, record.StyleOfCause);
        WriteCsvText(csv, record.Location);
    }

    private static void WriteCsvStatus<T>(CsvWriter csv, T? status) where T : struct, Enum
    {
        if (status is { } value && !Enum.IsDefined(value))
        {
            csv.WriteField(Convert.ToInt32(value, CultureInfo.InvariantCulture));
            return;
        }

        WriteCsvText(csv, status.HasValue ? OrderReportingDescriptions.DescribeStatus(status.Value.ToString()) : null);
    }

    private static void WriteCsvTimestamp(CsvWriter csv, DateTime? timestamp) =>
        csv.WriteField<DateTimeOffset>(ToReportTimestamp(timestamp)?.ToOffset(BcTimeZone.Instance.BaseUtcOffset),
            "yyyy-MM-dd HH:mm:ss zzz");

    private static void WriteCsvText(CsvWriter csv, string? value)
    {
        // CsvHelper checks only the first ASCII character. Apply its escape to obscured and full-width triggers too.
        if (!string.IsNullOrEmpty(value) && !FormulaTriggers.Contains(value[0]))
        {
            foreach (var character in value.EnumerateRunes())
            {
                if (character.Value is '＝' or '＋' or '－' or '＠'
                    || (character.IsAscii && FormulaTriggers.Contains((char)character.Value)))
                {
                    csv.WriteField(FormulaEscape + value, CsvQuoting.Always);
                    return;
                }

                if (!Rune.IsWhiteSpace(character) && !Rune.IsControl(character)
                    && Rune.GetUnicodeCategory(character) != UnicodeCategory.Format)
                {
                    break;
                }
            }
        }

        csv.WriteField(value);
    }

    public async Task<OrderSearchJudgesResponse> GetSearchJudgesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var judgesTask = GetJudgesAsync();
        var assignedJudges = await repository.GetAssignedJudgeOptionsAsync(cancellationToken);
        var judgeNames = BuildJudgeNameLookup(await judgesTask.WaitAsync(cancellationToken));
        var options = assignedJudges.Select(judge => new OrderSearchJudgeOption(judge.JudgeId,
            ResolveJudgeName(judgeNames, judge.JudgeId, judge.PersistedName))).ToArray();

        cancellationToken.ThrowIfCancellationRequested();
        return new OrderSearchJudgesResponse(options);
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
            foreach (var judge in judges.Where(judge => !string.IsNullOrWhiteSpace(judge.FullName)))
            {
                names.TryAdd(judge.PersonId, judge.FullName);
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
