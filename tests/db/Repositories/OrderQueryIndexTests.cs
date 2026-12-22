#nullable enable

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore;
using MongoDB.EntityFrameworkCore.Extensions;
using Scv.Db.Contants;
using Scv.Db.Models;
using Scv.Models.Order;
using Xunit;
using Xunit.Abstractions;

namespace tests.db.Repositories;

public sealed class OrderQueryIndexTests(ITestOutputHelper output) : OrderQueryMongoTest
{
    private static readonly BsonDocument[] ExpectedOrderKeys =
    [
        new("OrderRequest.Referral.PackageId", 1),
        new() { { "Ent_Dtm", -1 }, { "_id", -1 } },
        new() { { "JudgeId", 1 }, { "Ent_Dtm", -1 }, { "_id", -1 } }
    ];

    [OrderQueryMongoFact]
    public async Task CreatesOnlyDeclaredOrderIndexesAndPreservesExistingIndexes()
    {
        var model = Context.GetService<IDesignTimeModel>().Model;
        var order = model.FindEntityType(typeof(Order))!;
        var request = order.FindNavigation(nameof(Order.OrderRequest))!.TargetEntityType;
        var referral = request.FindNavigation(nameof(OrderRequest.Referral))!.TargetEntityType;
        Assert.Equal(CollectionNameConstants.ORDERS, order.GetCollectionName());
        Assert.Same(order, request.FindOwnership()!.PrincipalEntityType);
        Assert.Same(request, referral.FindOwnership()!.PrincipalEntityType);
        Assert.Same(order, referral.GetDocumentRoot());
        Assert.Equal(new[] { "OrderRequest", "Referral" }, referral.GetDocumentPath());

        var modelIndexes = model.GetEntityTypes().Where(entity => entity.GetDocumentRoot() == order)
            .SelectMany(entity => entity.GetDeclaredIndexes()).ToArray();
        Assert.Equal(ExpectedOrderKeys.Length, modelIndexes.Length);
        Assert.All(modelIndexes, index => Assert.False(index.IsUnique));
        foreach (var expected in ExpectedOrderKeys)
        {
            Assert.Single(modelIndexes, index => IndexKeys(index).Equals(expected));
        }

        await AssertOrderSerializationAsync();
        await Orders.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(new BsonDocument("StyleOfCause", 1),
            new CreateIndexOptions { Name = "unmanaged_style" }));

        var users = Database.GetCollection<BsonDocument>(CollectionNameConstants.USERS);
        var userIndex = Assert.Single(model.FindEntityType(typeof(User))!.GetDeclaredIndexes());
        await users.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(new BsonDocument("Email", 1),
            new CreateIndexOptions { Name = userIndex.Name, Unique = true }));
        var usersBefore = await ListIndexesAsync(users);
        var ordersBefore = await ListIndexesAsync(Orders);
        Assert.Equal(2, ordersBefore.Length);

        await Context.Database.CreateMissingIndexesAsync();
        var afterFirst = await ListIndexesAsync(Orders);
        Assert.Equal(ordersBefore.Length + ExpectedOrderKeys.Length, afterFirst.Length);
        Assert.All(ordersBefore, spec => Assert.Contains(spec, afterFirst));
        Assert.Equal(usersBefore, await ListIndexesAsync(users));
        foreach (var keys in ExpectedOrderKeys)
        {
            var spec = Assert.Single(afterFirst, candidate => candidate["key"].Equals(keys));
            Assert.Equal(BsonBoolean.False, spec.GetValue("unique", BsonBoolean.False));
            Assert.Equal(BsonBoolean.False, spec.GetValue("sparse", BsonBoolean.False));
            Assert.False(spec.Contains("partialFilterExpression"));
            Assert.False(spec.Contains("expireAfterSeconds"));
            Assert.False(spec.Contains("collation"));
            output.WriteLine(spec.ToJson());
        }

        await Context.Database.CreateMissingIndexesAsync();
        Assert.Equal(afterFirst, await ListIndexesAsync(Orders));
        Assert.Equal(usersBefore, await ListIndexesAsync(users));
    }

    [OrderQueryMongoFact]
    public async Task ReportsExecutionStatsForRepresentativeProductionQueries()
    {
        const int orderCount = 14_384;
        var from = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var statuses = Enum.GetValues<OrderStatus>();
        await Orders.InsertManyAsync(Enumerable.Range(1, orderCount).Select(i => SyntheticOrder(i, from.AddMinutes(i * 37),
            judge: i % 83, package: i / 2, status: statuses[i % statuses.Length])));
        await Context.Database.CreateMissingIndexesAsync();

        await ExplainPageAsync("Default unfiltered page", new(), orderCount, 50);
        await ExplainPageAsync("Received date range", new()
        {
            ReceivedFromUtc = from.AddMinutes(7000 * 37),
            ReceivedToUtcExclusive = from.AddMinutes(7020 * 37)
        }, 20, 20);
        await ExplainPageAsync("Exact package lookup", new() { PackageNumber = 4321 }, 2, 2);
        await ExplainPageAsync("Judge-filtered page", new() { JudgeId = 17 }, (orderCount - 17) / 83 + 1, 50);

        ResetEvidence();
        Assert.Equal(83, (await Repository.GetAssignedJudgeOptionsAsync()).Count);
        await ExplainAsync("Ordered judge metadata scan", Assert.Single(OrderAggregates), orderCount);
    }

    private async Task AssertOrderSerializationAsync()
    {
        var time = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var order = new Order
        {
            OrderRequest = new OrderRequest { Referral = new Referral { PackageId = 42, SentToName = "Synthetic judge" } },
            JudgeId = 17,
            Ent_Dtm = time,
            Upd_Dtm = time,
            Status = OrderStatus.Unapproved,
            SubmitStatus = SubmitStatus.Pending,
            DocumentData = [1, 2, 3],
            SupportingDocumentData = [4, 5, 6]
        };
        Context.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;
        Context.Orders.Add(order);
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();

        var document = await Orders.Find(new BsonDocument("_id", ObjectId.Parse(order.Id))).SingleAsync();
        Assert.Equal(BsonType.ObjectId, document["_id"].BsonType);
        Assert.Equal(time, document["Ent_Dtm"].AsBsonDateTime.ToUniversalTime());
        Assert.Equal(17, document["JudgeId"].AsInt32);
        Assert.Equal(0, document["Status"].AsInt32);
        Assert.Equal(42, document["OrderRequest"]["Referral"]["PackageId"].AsInt32);
        Assert.Equal("Synthetic judge", document["OrderRequest"]["Referral"]["SentToName"].AsString);
        Assert.Equal(order.DocumentData, document["DocumentData"].AsBsonBinaryData.Bytes);
        Assert.Equal(order.SupportingDocumentData, document["SupportingDocumentData"].AsBsonBinaryData.Bytes);
    }

    private async Task ExplainPageAsync(string name, OrderSearchCriteria criteria, int total, int returned)
    {
        ResetEvidence();
        var page = await Repository.SearchAsync(criteria, 0, 50);
        Assert.Equal(total, page.TotalCount);
        Assert.Equal(returned, page.Records.Count);
        Assert.Equal(2, OrderAggregates.Count);
        await ExplainAsync($"{name} count", OrderAggregates.First(), expectedRows: 1);
        await ExplainAsync($"{name} page", OrderAggregates.Last(), returned);
    }

    private async Task ExplainAsync(string name, BsonDocument aggregate, int expectedRows)
    {
        var explain = await Database.RunCommandAsync<BsonDocument>(new BsonDocument
        {
            { "explain", new BsonDocument { { "aggregate", aggregate["aggregate"] }, { "pipeline", aggregate["pipeline"] },
                { "cursor", new BsonDocument() } } },
            { "verbosity", "executionStats" }
        });

        // MongoDB can report execution data at the top level or inside an aggregation $cursor stage.
        var stages = explain.GetValue("stages", new BsonArray()).AsBsonArray.Select(stage => stage.AsBsonDocument).ToArray();
        var cursor = explain.Contains("executionStats") ? explain : stages.Single(stage => stage.Contains("$cursor"))["$cursor"].AsBsonDocument;
        var stats = cursor["executionStats"].AsBsonDocument;
        var winning = cursor["queryPlanner"]["winningPlan"].AsBsonDocument;
        var blockingSort = ContainsSort(winning) || stages.Any(stage => stage.Contains("$sort"));
        var returned = stages.Length == 0 ? stats["nReturned"] : stages[^1]["nReturned"];
        output.WriteLine($"{name} — keys examined {stats["totalKeysExamined"]}, documents examined {stats["totalDocsExamined"]}, "
            + $"returned {returned}, blocking sort {blockingSort}");
        output.WriteLine(winning.ToJson());
        if (stages.Length != 0)
            output.WriteLine($"Aggregation stages {string.Join(", ", stages.Select(stage => stage.GetElement(0).Name))}");
        Assert.Equal(expectedRows, returned.ToInt32());
    }

    private static bool ContainsSort(BsonValue value) => value switch
    {
        BsonDocument document => document.GetValue("stage", BsonNull.Value).Equals(new BsonString("SORT"))
            || document.Elements.Any(element => ContainsSort(element.Value)),
        BsonArray array => array.Any(ContainsSort),
        _ => false
    };

    private static BsonDocument IndexKeys(IIndex index)
    {
        var path = index.DeclaringEntityType.GetDocumentPath();
        var descending = index.IsDescending;
        return new BsonDocument(index.Properties.Select((property, i) => new BsonElement(
            string.Join('.', path.Append(property.GetElementName())),
            descending != null && (descending.Count == 0 || descending[i]) ? -1 : 1)));
    }

    private static async Task<BsonDocument[]> ListIndexesAsync(IMongoCollection<BsonDocument> collection)
    {
        using var cursor = await collection.Indexes.ListAsync();
        return (await cursor.ToListAsync()).OrderBy(spec => spec["name"].AsString, StringComparer.Ordinal).ToArray();
    }
}
