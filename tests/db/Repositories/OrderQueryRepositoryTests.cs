#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;
using Scv.Models.Order;
using Xunit;

namespace tests.db.Repositories;

public sealed class OrderQueryRepositoryTests : OrderQueryMongoTest
{
    private static readonly DateTime Lower = new(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Upper = Lower.AddHours(1);

    private static readonly string[] ReportFields = ["_id", "Id", "PackageId", "JudgeId", "SentToName", "CourtListTypeCd",
        "PriorityType", "Status", "SubmitStatus", "Signed", "Ent_Dtm", "Upd_Dtm", "ProcessedDate", "FullFileNo",
        "StyleOfCause", "CourtLocationDesc"];

    [OrderQueryMongoFact]
    public async Task GetByIdUsesOnlyTheMongoIdAndProjectsReportingFields()
    {
        var notified = SyntheticOrder(2, Lower, judge: 22, signed: true, status: OrderStatus.OrderMade);
        notified.Add("ReassignmentNotificationsSent", 2);
        notified.Add("ReminderNotificationsSent", 5);
        await Orders.InsertManyAsync([
            SyntheticOrder(1, Lower),
            notified,
            new BsonDocument("_id", ObjectId.Parse(IdText(3)))
        ]);

        var order = await Repository.GetByIdAsync(IdText(2));
        Assert.Equal(new OrderSearchRecord(IdText(2), 42, 22, "Filler", "PFM", "OTHR", OrderStatus.OrderMade,
            SubmitStatus.Pending, true, Lower, Lower.AddMinutes(10), Lower.AddMinutes(20), "SYNTHETIC-2", "Style 2",
            "Synthetic court")
        { ReassignmentNotificationsSent = 2 }, order);
        Assert.Equal(new OrderSearchRecord(IdText(3), null, null, null, null, null, null, null, null, null, null,
            null, null, null, null), await Repository.GetByIdAsync(IdText(3)));
        Assert.Null(await Repository.GetByIdAsync(IdText(4)));

        Assert.Equal(3, OrderAggregates.Count);
        Assert.All(OrderAggregates, query =>
        {
            AssertPipeline(query, "$match", "$limit", "$project");
            Assert.DoesNotContain(query["pipeline"].AsBsonArray, stage =>
                stage.AsBsonDocument.Contains("$sort") || stage.AsBsonDocument.Contains("$skip")
                    || stage.AsBsonDocument.Contains("$count"));
        });
        AssertWireFields(ReportFields, "_v", "ReassignmentNotificationsSent");
        Assert.Empty(Context.ChangeTracker.Entries());
    }

    [OrderQueryMongoFact]
    public async Task SearchProjectsMetadataAndKeepsOrdersWithMissingValues()
    {
        await SeedAsync();
        var explicitNulls = new BsonDocument("_id", ObjectId.Parse(IdText(15)));
        foreach (var field in new[] { "OrderRequest", "JudgeId", "Status", "SubmitStatus", "Signed", "Ent_Dtm", "Upd_Dtm",
            "ProcessedDate", "StyleOfCause" })
        {
            explicitNulls.Add(field, BsonNull.Value);
        }
        await Orders.InsertOneAsync(explicitNulls);
        var page = await Repository.SearchAsync(new(), 0, 200, OrderSearchSortField.OrderId, descending: false);

        Assert.Equal(112, page.TotalCount);
        Assert.Equal(Enumerable.Range(1, 15).Concat(Enumerable.Range(100, 97)).Select(IdText), page.Records.Select(row => row.OrderId));
        Assert.Equal(new OrderSearchRecord(IdText(1), 42, 11, "Older name", "PFM", "OTHR", OrderStatus.Unapproved,
            SubmitStatus.Pending, false, Lower, Lower.AddMinutes(10), Lower.AddMinutes(20), "SYNTHETIC-1", "Style 1",
            "Synthetic court"), page.Records[0]);
        var missing = new OrderSearchRecord(IdText(11), null, null, null, null, null, null, null, null, null, null,
            null, null, null, null);
        Assert.Equal(missing, page.Records[10]);
        Assert.Equal(missing with { OrderId = IdText(15) }, page.Records[14]);
        Assert.Null(page.Records[1].SubmitStatus);
        Assert.Null(page.Records[1].ProcessedUtc);
        Assert.Null(page.Records[1].StyleOfCause);
        Assert.Null(page.Records[2].UpdatedUtc);
        Assert.Null(page.Records[2].SubmitStatus);
        Assert.Null(page.Records[2].ProcessedUtc);
        Assert.All(page.Records.Skip(11).Take(3), row =>
        {
            Assert.Null(row.PackageNumber);
            Assert.Null(row.PersistedJudgeName);
            Assert.Null(row.OrderTypeCode);
            Assert.Null(row.PriorityCode);
        });
        Assert.Null(page.Records[11].FileNumber);
        Assert.Equal("SYNTHETIC-13", page.Records[12].FileNumber);
        Assert.Equal(0, page.Records[13].JudgeId);
        Assert.All(page.Records.SelectMany(row => new[] { row.ReceivedUtc, row.UpdatedUtc, row.ProcessedUtc }),
            date => Assert.True(date == null || date.Value.Kind == DateTimeKind.Utc));
        Assert.Empty(Context.ChangeTracker.Entries());

        Assert.Equal(2, OrderAggregates.Count);
        AssertPipeline(OrderAggregates.First(), "$count");
        AssertPipeline(OrderAggregates.Last(), "$sort", "$limit", "$project");
        AssertWireFields(ReportFields, "_v");
    }

    [OrderQueryMongoFact]
    public async Task SearchFiltersExactlyAndCombinesCriteria()
    {
        await SeedAsync();

        await ExpectIds(new() { OrderId = IdText(4) }, [4]);
        await ExpectIds(new() { OrderId = IdText(15) }, []);
        await ExpectIds(new() { PackageNumber = 99 }, [6]);
        await ExpectIds(new() { PackageNumber = 42 }, new[] { 1, 2, 3, 4, 5, 7, 8, 9, 10 }.Concat(Enumerable.Range(100, 97)));
        await ExpectIds(new() { JudgeId = 0 }, [14]);
        await ExpectIds(new() { JudgeId = 22 }, [5, 7, 12, 13]);
        await ExpectIds(new() { OrderTypeCode = "PFA" }, [6]);
        await ExpectIds(new() { OrderTypeCode = "PF" }, []);
        await ExpectIds(new() { PriorityCode = "CRTD" }, [6]);
        await ExpectIds(new() { PriorityCode = "" }, [2, 3, 4, 11, 12, 13, 14]);
        await ExpectIds(new() { PriorityCode = "OTHR" }, new[] { 1, 5, 7, 8, 9, 10 }.Concat(Enumerable.Range(100, 97)));
        await ExpectIds(new() { Signed = true }, [9]);
        await ExpectIds(new() { Signed = false },
            new[] { 1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 13, 14 }.Concat(Enumerable.Range(100, 97)));
        await ExpectIds(new() { Signed = false, JudgeId = 22 }, [5, 7, 12, 13]);
        await ExpectIds(new() { ReceivedFromUtc = Upper }, [7]);
        await ExpectIds(new() { ReceivedToUtcExclusive = Lower }, [8]);
        await ExpectIds(new OrderSearchCriteria
        {
            OrderId = IdText(1),
            PackageNumber = 42,
            JudgeId = 11,
            OrderTypeCode = "PFM",
            PriorityCode = "OTHR",
            Status = OrderStatus.Unapproved,
            SubmitStatus = SubmitStatus.Pending,
            Signed = false,
            ReceivedFromUtc = Lower,
            ReceivedToUtcExclusive = Upper
        }, [1]);
    }

    [OrderQueryMongoFact]
    public async Task SearchMatchesEveryStatusAndSubmitStatusIncludingZero()
    {
        var statuses = Enum.GetValues<OrderStatus>();
        var submitStatuses = Enum.GetValues<SubmitStatus>();
        await Orders.InsertManyAsync(statuses.Select((status, i) => SyntheticOrder(i + 1, Lower, status: status))
            .Concat(submitStatuses.Select((status, i) => SyntheticOrder(i + 100, Lower, package: 0, submitStatus: status))));

        foreach (var (status, i) in statuses.Select((status, i) => (status, i)))
        {
            await ExpectIds(new() { Status = status, PackageNumber = 42 }, [i + 1]);
        }

        foreach (var (status, i) in submitStatuses.Select((status, i) => (status, i)))
        {
            await ExpectIds(new() { SubmitStatus = status, PackageNumber = 0 }, [i + 100]);
        }
        var zeroPackage = await Repository.SearchAsync(new() { PackageNumber = 0 }, 0, 1);
        Assert.Equal(0, Assert.Single(zeroPackage.Records).PackageNumber);
    }

    [OrderQueryMongoFact]
    public async Task SearchPaginatesDeterministicallyAndExportEnumeratesEveryMatchingBatch()
    {
        await SeedAsync();
        var criteria = new OrderSearchCriteria
        {
            PackageNumber = 42,
            ReceivedFromUtc = Lower,
            ReceivedToUtcExclusive = Upper,
            Signed = false,
            Status = OrderStatus.Unapproved
        };
        var expected = new[] { 4, 3, 2, 5 }.Concat(Enumerable.Range(100, 97).Reverse()).Append(1).Select(IdText);

        var page = await Repository.SearchAsync(criteria, 1, 3);
        Assert.Equal(102, page.TotalCount);
        Assert.Equal(expected.Skip(1).Take(3), page.Records.Select(row => row.OrderId));
        AssertPipeline(OrderAggregates.First(), "$match", "$count");
        AssertPipeline(OrderAggregates.Last(), "$match", "$sort", "$skip", "$limit", "$project");
        Assert.Equal(new BsonDocument { { "Ent_Dtm", -1 }, { "_id", -1 } }, SortKeys(OrderAggregates.Last()));

        var beyond = await Repository.SearchAsync(criteria, 102, 10);
        Assert.Equal(102, beyond.TotalCount);
        Assert.Empty(beyond.Records);
        var empty = await Repository.SearchAsync(new() { PackageNumber = 999 }, 0, 3);
        Assert.Equal(0, empty.TotalCount);
        Assert.Empty(empty.Records);

        ResetEvidence();
        var index = 0;
        await foreach (var row in Repository.ExportAsync(criteria))
        {
            Assert.Equal(expected.ElementAt(index), row.OrderId);
            if (index is >= 1 and <= 3)
                Assert.Equal(page.Records[index - 1], row);
            index++;
        }

        Assert.Equal(page.TotalCount, index);
        AssertPipeline(Assert.Single(OrderAggregates), "$match", "$sort", "$project");
        Assert.Equal(new BsonDocument { { "Ent_Dtm", -1 }, { "_id", -1 } }, SortKeys(OrderAggregates.Single()));
        Assert.DoesNotContain(OrderAggregates.Single()["pipeline"].AsBsonArray, stage =>
            stage.AsBsonDocument.Contains("$limit") || stage.AsBsonDocument.Contains("$skip"));
        Assert.Contains(Batches, batch => batch.IsContinuation && batch.RowCount > 0);
        Assert.Equal(index, Batches.Sum(batch => batch.RowCount));
        AssertWireFields(ReportFields);
    }

    [OrderQueryMongoFact]
    public async Task SearchTranslatesEachSortInBothDirections()
    {
        await SeedAsync();
        var nullType = SyntheticOrder(15, Lower);
        nullType["OrderRequest"]["Referral"]["CourtListTypeCd"] = BsonNull.Value;
        await Orders.InsertManyAsync([
            nullType,
            SyntheticOrder(16, Lower, type: "", priority: "Legacy"),
            SyntheticOrder(17, Lower, type: "Legacy")
        ]);

        (OrderSearchSortField Field, string Key)[] sorts =
        [
            (OrderSearchSortField.OrderId, "_id"),
            (OrderSearchSortField.PackageNumber, "OrderRequest.Referral.PackageId"),
            (OrderSearchSortField.Status, "Status"),
            (OrderSearchSortField.SubmitStatus, "SubmitStatus"),
            (OrderSearchSortField.Signed, "Signed"),
            (OrderSearchSortField.Received, "Ent_Dtm"),
            (OrderSearchSortField.OrderType, "OrderRequest.Referral.CourtListTypeCd"),
            (OrderSearchSortField.Priority, "OrderRequest.Referral.PriorityType")
        ];

        const int pageSize = 50;
        var documents = await Orders.Find(new BsonDocument()).ToListAsync();
        foreach (var (field, key) in sorts)
        {
            foreach (var descending in new[] { false, true })
            {
                var sort = new BsonDocument(key, descending ? -1 : 1);
                if (key != "_id") sort.Add("_id", -1);
                var ordered = descending ? documents.OrderByDescending(KeyValue) : documents.OrderBy(KeyValue);
                var expected = ordered.ThenByDescending(doc => doc["_id"]).Select(doc => doc["_id"].ToString()).ToArray();

                for (var offset = 0; offset < documents.Count; offset += pageSize)
                {
                    ResetEvidence();
                    var page = await Repository.SearchAsync(new(), offset, pageSize, field, descending);

                    Assert.Equal(documents.Count, page.TotalCount);
                    Assert.Equal(expected.Skip(offset).Take(pageSize), page.Records.Select(row => row.OrderId));
                    Assert.Collection(OrderAggregates,
                        count => AssertPipeline(count, "$count"),
                        query =>
                        {
                            AssertPipeline(query, offset == 0
                                ? ["$sort", "$limit", "$project"]
                                : ["$sort", "$skip", "$limit", "$project"]);
                            Assert.Equal(sort, SortKeys(query));
                        });
                }

                BsonValue KeyValue(BsonDocument doc) => key.Split('.').Aggregate((BsonValue)doc, (value, fieldName) =>
                    value is BsonDocument nested ? nested.GetValue(fieldName, BsonNull.Value) : BsonNull.Value);
            }
        }
    }

    [OrderQueryMongoFact]
    public async Task ExportReleasesCursorOnEarlyDisposalAndCancellation()
    {
        await SeedAsync();
        var rows = Repository.ExportAsync(new());
        Assert.Empty(OrderAggregates);

        await using (var enumerator = rows.GetAsyncEnumerator())
        {
            Assert.True(await enumerator.MoveNextAsync());
            Assert.Equal(IdText(7), enumerator.Current.OrderId);
            Assert.Empty(KilledCursors);
        }
        AssertCursorReleased();

        ResetEvidence();
        using var cancellation = new CancellationTokenSource();
        await using (var enumerator = rows.GetAsyncEnumerator(cancellation.Token))
        {
            Assert.True(await enumerator.MoveNextAsync());
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await enumerator.MoveNextAsync(); });
        }
        AssertCursorReleased();

        ResetEvidence();
        await using var cancelled = Repository.ExportAsync(new(), cancellation.Token).GetAsyncEnumerator();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await cancelled.MoveNextAsync(); });
        Assert.Empty(OrderAggregates);
    }

    [OrderQueryMongoFact]
    public async Task JudgeOptionsUseLatestNonblankNameAndKeepHistoricalAndBlankEntries()
    {
        await SeedAsync();
        var missingJudge = SyntheticOrder(15, Upper, name: "Missing judge ID");
        missingJudge.Remove("JudgeId");
        var nullJudge = SyntheticOrder(16, Upper, name: "Null judge ID");
        nullJudge["JudgeId"] = BsonNull.Value;
        var undatedOrder = SyntheticOrder(17, Upper, judge: 11, name: "Undated name");
        undatedOrder.Remove("Ent_Dtm");
        await Orders.InsertManyAsync([missingJudge, nullJudge, undatedOrder]);

        var options = await Repository.GetAssignedJudgeOptionsAsync();

        Assert.Equal(new AssignedJudgeOption[] { new(0, null), new(11, "Tie winner"), new(22, null), new(51, "Historical judge") }, options);
        var command = Assert.Single(OrderAggregates);
        AssertPipeline(command, "$sort", "$project");
        Assert.Equal(new BsonDocument { { "JudgeId", 1 }, { "Ent_Dtm", -1 }, { "_id", -1 } }, SortKeys(command));
        Assert.Equal(114, Batches.Sum(batch => batch.RowCount));
        AssertWireFields(["_id", "Id", "JudgeId", "SentToName", "Ent_Dtm"]);
    }

    private async Task ExpectIds(OrderSearchCriteria criteria, IEnumerable<int> ids)
    {
        var expected = ids.Select(IdText).ToArray();
        var page = await Repository.SearchAsync(criteria, 0, 200, OrderSearchSortField.OrderId, descending: false);
        Assert.Equal(expected.Length, page.TotalCount);
        Assert.Equal(expected, page.Records.Select(row => row.OrderId));
    }

    private Task SeedAsync()
    {
        BsonDocument[] rows =
        [
            SyntheticOrder(1, Lower, name: "Older name"),
            SyntheticOrder(2, Lower.AddMinutes(2), name: "Tied name"),
            SyntheticOrder(3, Lower.AddMinutes(2), name: "Tie winner"),
            SyntheticOrder(4, Lower.AddMinutes(3), name: "  ", priority: ""),
            SyntheticOrder(5, Lower.AddMinutes(1), judge: 22, name: ""),
            SyntheticOrder(6, Lower.AddMinutes(1), name: "Other package", package: 99, type: "PFA", priority: "CRTD"),
            SyntheticOrder(7, Upper, judge: 22, name: " "),
            SyntheticOrder(8, Lower.AddMilliseconds(-1), judge: 51, name: "Historical judge", status: OrderStatus.OrderMade),
            SyntheticOrder(9, Lower.AddMinutes(1), signed: true),
            SyntheticOrder(10, Lower.AddMinutes(1), status: OrderStatus.Pending),
            SyntheticOrder(11, Lower, judge: 22),
            SyntheticOrder(12, Lower, judge: 22),
            SyntheticOrder(13, Lower, judge: 22),
            SyntheticOrder(14, Lower, judge: 0)
        ];
        rows[0]["ReassignmentNotificationsSent"] = 2;
        rows[1]["OrderRequest"]["Referral"]["PriorityType"] = BsonNull.Value;
        rows[1]["SubmitStatus"] = BsonNull.Value;
        rows[1]["ProcessedDate"] = BsonNull.Value;
        rows[1]["StyleOfCause"] = BsonNull.Value;
        rows[2]["OrderRequest"]["Referral"].AsBsonDocument.Remove("PriorityType");
        rows[2].Remove("Upd_Dtm");
        rows[2].Remove("SubmitStatus");
        rows[2].Remove("ProcessedDate");
        foreach (var key in new[] { "OrderRequest", "JudgeId", "Status", "SubmitStatus", "Signed", "Ent_Dtm", "Upd_Dtm",
            "ProcessedDate", "StyleOfCause" })
        {
            rows[10].Remove(key);
        }
        rows[11]["OrderRequest"] = BsonNull.Value;
        rows[12]["OrderRequest"].AsBsonDocument.Remove("Referral");
        rows[13]["OrderRequest"]["Referral"] = BsonNull.Value;

        return Orders.InsertManyAsync(rows.Concat(Enumerable.Range(100, 97).Select(id => SyntheticOrder(id, Lower))));
    }

    private void AssertCursorReleased()
    {
        var batch = Assert.Single(Batches);
        Assert.False(batch.IsContinuation);
        Assert.NotEqual(0, batch.CursorId);
        Assert.Contains(batch.CursorId, KilledCursors);
    }

    private static string IdText(int id) => id.ToString("x24", CultureInfo.InvariantCulture);
}
