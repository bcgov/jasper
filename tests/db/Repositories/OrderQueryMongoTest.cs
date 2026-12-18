#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using Scv.Db.Contants;
using Scv.Db.Contexts;
using Scv.Db.Repositories;
using Scv.Models.Order;
using Xunit;

namespace tests.db.Repositories;

public sealed class OrderQueryMongoFactAttribute : FactAttribute
{
    public OrderQueryMongoFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(OrderQueryMongoTest.PortVariable) == null
            && Environment.GetEnvironmentVariable(OrderQueryMongoTest.ProcessVariable) == null)
        {
            Skip = "Supply the published loopback port and process ID of an isolated MongoDB container.";
        }
    }
}

public abstract class OrderQueryMongoTest : IAsyncLifetime
{
    internal const string PortVariable = "JASPER_ORDER_TEST_MONGO_PORT";
    internal const string ProcessVariable = "JASPER_ORDER_TEST_MONGO_PROCESS_ID";

    private readonly string _databaseName = $"jasper_order_step1_{Guid.NewGuid():N}";
    private readonly ConcurrentDictionary<int, byte> _orderReads = new();
    private MongoClient? _client;
    private bool _verifiedProcess;

    protected JasperDbContext Context { get; private set; } = null!;
    protected IMongoDatabase Database { get; private set; } = null!;
    protected IMongoCollection<BsonDocument> Orders => Database.GetCollection<BsonDocument>(CollectionNameConstants.ORDERS);
    protected OrderQueryRepository Repository { get; private set; } = null!;
    protected ConcurrentQueue<BsonDocument> OrderAggregates { get; } = new();
    protected ConcurrentQueue<(long CursorId, int RowCount, bool IsContinuation)> Batches { get; } = new();
    protected ConcurrentQueue<long> KilledCursors { get; } = new();
    private ConcurrentDictionary<string, byte> WireFields { get; } = new();
    private ConcurrentQueue<string> NonScalarWireFields { get; } = new();

    public async Task InitializeAsync()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable(PortVariable), out var port) || port is < 1 or > 65535
            || !ObjectId.TryParse(Environment.GetEnvironmentVariable(ProcessVariable), out var expectedProcess))
        {
            throw new InvalidOperationException($"Supply both {PortVariable} and {ProcessVariable} for the isolated MongoDB container.");
        }

        _client = new MongoClient(new MongoClientSettings
        {
            Server = new MongoServerAddress("127.0.0.1", port),
            DirectConnection = true,
            ServerSelectionTimeout = TimeSpan.FromSeconds(5),
            ClusterConfigurator = builder => builder.Subscribe<CommandStartedEvent>(ObserveCommand)
                .Subscribe<CommandSucceededEvent>(ObserveReply)
        });

        var hello = await _client.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1));
        if (hello.Contains("setName") || hello.Contains("msg")
            || hello["topologyVersion"]["processId"].AsObjectId != expectedProcess)
        {
            _client.Dispose();
            _client = null;
            throw new InvalidOperationException("The loopback endpoint did not identify the disposable standalone MongoDB process.");
        }
        _verifiedProcess = true;

        Database = _client.GetDatabase(_databaseName);
        var options = new DbContextOptionsBuilder<JasperDbContext>().UseMongoDB(_client, _databaseName)
            .AddInterceptors(new RejectEntityMaterialization()).Options;
        Context = new JasperDbContext(options);
        Repository = new OrderQueryRepository(Context);
    }

    public async Task DisposeAsync()
    {
        try
        {
            if (Context != null) await Context.DisposeAsync();
            if (_verifiedProcess) await _client!.DropDatabaseAsync(_databaseName);
        }
        finally
        {
            _client?.Dispose();
        }
    }

    protected void ResetEvidence()
    {
        OrderAggregates.Clear();
        Batches.Clear();
        KilledCursors.Clear();
        WireFields.Clear();
        NonScalarWireFields.Clear();
        _orderReads.Clear();
    }

    protected void AssertWireFields(IEnumerable<string> allowed, params string[] additional)
    {
        var fields = allowed.Concat(additional).ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(WireFields);
        Assert.DoesNotContain(WireFields.Keys, field => !fields.Contains(field));
        Assert.Empty(NonScalarWireFields);
    }

    protected static void AssertPipeline(BsonDocument command, params string[] expectedStages)
    {
        var stages = command["pipeline"].AsBsonArray.Select(stage => stage.AsBsonDocument.GetElement(0).Name).ToArray();
        var next = 0;
        foreach (var expected in expectedStages)
        {
            var position = Array.IndexOf(stages, expected, next);
            Assert.True(position >= 0, $"Missing or out-of-order {expected} in {string.Join(", ", stages)}.");
            next = position + 1;
        }
    }

    protected static BsonDocument SortKeys(BsonDocument command) => command["pipeline"].AsBsonArray
        .Select(stage => stage.AsBsonDocument).Single(stage => stage.Contains("$sort"))["$sort"].AsBsonDocument;

    protected static BsonDocument SyntheticOrder(int id, DateTime received, int judge = 11, string name = "Filler",
        int package = 42, bool signed = false, OrderStatus status = OrderStatus.Unapproved,
        SubmitStatus submitStatus = SubmitStatus.Pending, string type = "PFM", string priority = "OTHR") => new()
    {
        { "_id", ObjectId.Parse(id.ToString("x24", CultureInfo.InvariantCulture)) },
        { "OrderRequest", new BsonDocument
            {
                { "FullFileNo", $"SYNTHETIC-{id}" },
                { "CourtLocationDesc", "Synthetic court" },
                { "CourtClassCd", "UNNEEDED" },
                { "Referral", new BsonDocument
                    {
                        { "PackageId", package }, { "SentToName", name }, { "CourtListTypeCd", type },
                        { "PriorityType", priority }, { "ReferralNotesTxt", "Unneeded synthetic field" }
                    }
                }
            }
        },
        { "JudgeId", judge }, { "Status", (int)status }, { "SubmitStatus", (int)submitStatus }, { "Signed", signed },
        { "Ent_Dtm", received }, { "Upd_Dtm", received.AddMinutes(10) }, { "ProcessedDate", received.AddMinutes(20) },
        { "StyleOfCause", $"Style {id}" }, { "DocumentData", new BsonBinaryData([1, 2, 3]) },
        { "SupportingDocumentData", new BsonBinaryData([4, 5, 6]) }, { "Comments", "Unneeded synthetic field" }
    };

    private void ObserveCommand(CommandStartedEvent entry)
    {
        if (entry.DatabaseNamespace.DatabaseName != _databaseName) return;

        var command = entry.Command;
        if (entry.CommandName == "aggregate" && command["aggregate"] is BsonString collection
            && collection.Value == CollectionNameConstants.ORDERS)
        {
            OrderAggregates.Enqueue(command.DeepClone().AsBsonDocument);
            _orderReads.TryAdd(entry.RequestId, 0);
        }
        else if (entry.CommandName == "getMore" && command["collection"].AsString == CollectionNameConstants.ORDERS)
        {
            _orderReads.TryAdd(entry.RequestId, 0);
        }
    }

    private void ObserveReply(CommandSucceededEvent entry)
    {
        if (entry.DatabaseNamespace.DatabaseName != _databaseName) return;

        if (entry.CommandName == "killCursors")
        {
            foreach (var cursor in entry.Reply["cursorsKilled"].AsBsonArray)
                KilledCursors.Enqueue(cursor.ToInt64());
            return;
        }

        if (!_orderReads.TryRemove(entry.RequestId, out _)) return;

        var continued = entry.CommandName == "getMore";
        var cursorDoc = entry.Reply["cursor"].AsBsonDocument;
        var rows = cursorDoc[continued ? "nextBatch" : "firstBatch"].AsBsonArray;
        Batches.Enqueue((cursorDoc["id"].ToInt64(), rows.Count, continued));
        foreach (var field in rows.SelectMany(row => row.AsBsonDocument.Elements))
        {
            WireFields.TryAdd(field.Name, 0);
            if (field.Value.BsonType is BsonType.Binary or BsonType.Document or BsonType.Array)
                NonScalarWireFields.Enqueue(field.Name);
        }
    }

    private sealed class RejectEntityMaterialization : IMaterializationInterceptor
    {
        public InterceptionResult<object> CreatingInstance(MaterializationInterceptionData data, InterceptionResult<object> result)
            => throw new InvalidOperationException($"EF attempted to materialize {data.EntityType.ClrType.Name}.");
    }
}
