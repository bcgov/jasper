#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Scv.Db.Contexts;
using Scv.Db.Models;
using Scv.Models.Order;

namespace Scv.Db.Repositories;

public interface IOrderQueryRepository
{
    Task<OrderSearchRecord?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<OrderSearchPage> SearchAsync(OrderSearchCriteria criteria, int offset, int pageSize,
        OrderSearchSortField sortField = OrderSearchSortField.Received, bool descending = true,
        CancellationToken cancellationToken = default);

    /// <summary>Enumerate within the scope that owns this repository.</summary>
    IAsyncEnumerable<OrderSearchRecord> ExportAsync(OrderSearchCriteria criteria,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AssignedJudgeOption>> GetAssignedJudgeOptionsAsync(CancellationToken cancellationToken = default);
}

public sealed class OrderQueryRepository(JasperDbContext context) : IOrderQueryRepository
{
    public async Task<OrderSearchRecord?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        var match = context.Orders.AsNoTracking().Where(order => order.Id == id).Take(1);
        return await ReadRecordsAsync(match, cancellationToken, includeReassignmentCount: true)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<OrderSearchPage> SearchAsync(OrderSearchCriteria criteria, int offset, int pageSize,
        OrderSearchSortField sortField = OrderSearchSortField.Received, bool descending = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        cancellationToken.ThrowIfCancellationRequested();

        var matching = Filter(criteria);
        var page = Sort(matching, sortField, descending).Skip(offset).Take(pageSize);
        var totalCount = await matching.CountAsync(cancellationToken);
        var records = new List<OrderSearchRecord>();
        await foreach (var record in ReadRecordsAsync(page, cancellationToken))
        {
            records.Add(record);
        }

        return new OrderSearchPage(records, totalCount);
    }

    public IAsyncEnumerable<OrderSearchRecord> ExportAsync(OrderSearchCriteria criteria,
        CancellationToken cancellationToken = default) =>
        ReadRecordsAsync(Sort(Filter(criteria), OrderSearchSortField.Received, descending: true), cancellationToken);

    public async Task<IReadOnlyList<AssignedJudgeOption>> GetAssignedJudgeOptionsAsync(
        CancellationToken cancellationToken = default)
    {
        var rows = context.Orders.AsNoTracking().OrderBy(order => order.JudgeId)
            .ThenByDescending(order => order.Ent_Dtm).ThenByDescending(order => order.Id)
            .Select(order => new
            {
                JudgeId = (int?)order.JudgeId,
                order.OrderRequest.Referral.SentToName,
                Ent_Dtm = (DateTime?)order.Ent_Dtm,
                order.Id
            });

        var judges = new List<AssignedJudgeOption>();
        cancellationToken.ThrowIfCancellationRequested();
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.JudgeId is not int judgeId)
            {
                continue;
            }

            var name = string.IsNullOrWhiteSpace(row.SentToName) ? null : row.SentToName;
            // Rows are grouped by JudgeId and sorted newest first (Ent_Dtm, then
            // Id descending), so only the last added judge needs checking.
            // If newer rows have no usable name, keep the first non-blank name
            // from an older row as a fallback when PCSS cannot resolve the judge.
            if (judges.Count == 0 || judges[^1].JudgeId != judgeId)
            {
                judges.Add(new AssignedJudgeOption(judgeId, name));
            }
            else if (judges[^1].PersistedName is null && name is not null)
            {
                judges[^1] = new AssignedJudgeOption(judgeId, name);
            }
        }

        return judges;
    }

    private IQueryable<Order> Filter(OrderSearchCriteria criteria)
    {
        var orders = context.Orders.AsNoTracking();

        if (criteria.OrderId is string id)
            orders = orders.Where(order => order.Id == id);
        if (criteria.PackageNumber is int packageNumber)
            orders = orders.Where(order => order.OrderRequest.Referral.PackageId == packageNumber);
        if (criteria.JudgeId is int judgeId)
            orders = orders.Where(order => order.JudgeId == judgeId);
        if (criteria.OrderTypeCode is string orderTypeCode)
            orders = orders.Where(order => order.OrderRequest.Referral.CourtListTypeCd == orderTypeCode);
        if (criteria.PriorityCode == "")
            orders = orders.Where(order => order.OrderRequest.Referral.PriorityType == null
                || order.OrderRequest.Referral.PriorityType == "");
        else if (criteria.PriorityCode is string priorityCode)
            orders = orders.Where(order => order.OrderRequest.Referral.PriorityType == priorityCode);
        if (criteria.Status is OrderStatus status)
            orders = orders.Where(order => order.Status == status);
        if (criteria.SubmitStatus is SubmitStatus submitStatus)
            orders = orders.Where(order => order.SubmitStatus == submitStatus);
        if (criteria.Signed is bool signed)
            orders = orders.Where(order => order.Signed == signed);
        if (criteria.ReceivedFromUtc is DateTime from)
            orders = orders.Where(order => order.Ent_Dtm >= from);
        if (criteria.ReceivedToUtcExclusive is DateTime until)
            orders = orders.Where(order => order.Ent_Dtm < until);

        return orders;
    }

    private static IOrderedQueryable<Order> Sort(IQueryable<Order> orders, OrderSearchSortField field, bool descending)
    {
        return field switch
        {
            OrderSearchSortField.Received => By(order => order.Ent_Dtm),
            OrderSearchSortField.OrderId => descending ? orders.OrderByDescending(order => order.Id) : orders.OrderBy(order => order.Id),
            OrderSearchSortField.PackageNumber => By(order => order.OrderRequest.Referral.PackageId),
            OrderSearchSortField.Status => By(order => order.Status),
            OrderSearchSortField.SubmitStatus => By(order => order.SubmitStatus),
            OrderSearchSortField.Signed => By(order => order.Signed),
            OrderSearchSortField.OrderType => By(order => order.OrderRequest.Referral.CourtListTypeCd),
            OrderSearchSortField.Priority => By(order => order.OrderRequest.Referral.PriorityType),
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, null)
        };

        IOrderedQueryable<Order> By<TKey>(Expression<Func<Order, TKey>> key) =>
            (descending ? orders.OrderByDescending(key) : orders.OrderBy(key)).ThenByDescending(order => order.Id);
    }

    private static async IAsyncEnumerable<OrderSearchRecord> ReadRecordsAsync(IQueryable<Order> orders,
        [EnumeratorCancellation] CancellationToken cancellationToken, bool includeReassignmentCount = false)
    {
        // Keep the scalar projection in the form translated by MongoDB EF Core, including nullable casts for missing fields.
        var rows = orders.Select(order => new
        {
            order.Id,
            order.OrderRequest.Referral.PackageId,
            JudgeId = (int?)order.JudgeId,
            order.OrderRequest.Referral.SentToName,
            order.OrderRequest.Referral.CourtListTypeCd,
            order.OrderRequest.Referral.PriorityType,
            Status = (OrderStatus?)order.Status,
            order.SubmitStatus,
            Signed = (bool?)order.Signed,
            Ent_Dtm = (DateTime?)order.Ent_Dtm,
            Upd_Dtm = (DateTime?)order.Upd_Dtm,
            order.ProcessedDate,
            order.OrderRequest.FullFileNo,
            order.StyleOfCause,
            order.OrderRequest.CourtLocationDesc,
            ReassignmentNotificationsSent = includeReassignmentCount ? (int?)order.ReassignmentNotificationsSent : null
        });

        cancellationToken.ThrowIfCancellationRequested();
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new OrderSearchRecord(row.Id, row.PackageId, row.JudgeId, row.SentToName,
                row.CourtListTypeCd, row.PriorityType, row.Status, row.SubmitStatus, row.Signed, row.Ent_Dtm,
                row.Upd_Dtm, row.ProcessedDate, row.FullFileNo, row.StyleOfCause, row.CourtLocationDesc)
            {
                ReassignmentNotificationsSent = row.ReassignmentNotificationsSent ?? 0
            };
        }
    }
}
