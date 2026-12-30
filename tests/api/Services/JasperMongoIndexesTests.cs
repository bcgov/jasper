using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using Moq;
using Scv.Api.Services.EF;
using Xunit;

namespace tests.api.Services;

public class JasperMongoIndexesTests
{
    private const string Collection = "test_records";
    private const string CompoundName = "stored_name_1_rank_-1";
    private const string BucketName = "bucket_1";
    private readonly Mock<IMongoDatabase> _database = new(MockBehavior.Strict);
    private readonly Mock<IMongoIndexManager<BsonDocument>> _indexes = new(MockBehavior.Strict);
    private readonly RecordingLogger _logger = new();

    public JasperMongoIndexesTests()
    {
        var collection = new Mock<IMongoCollection<BsonDocument>>(MockBehavior.Strict);
        collection.SetupGet(value => value.Indexes).Returns(_indexes.Object);
        _database.Setup(db => db.GetCollection<BsonDocument>(Collection, null)).Returns(collection.Object);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("creation failure")]
    [InlineData("creation canceled")]
    [InlineData("verification failure")]
    [InlineData("verification canceled")]
    [InlineData("mismatch")]
    [InlineData("advanced configuration")]
    public async Task Initialization_ReconcilesIndexesBeforeInvokingSeeder(string scenario)
    {
        using var context = CreateContext(scenario == "advanced configuration");
        var calls = new List<string>();
        var initialList = true;
        _indexes.Setup(indexes => indexes.ListAsync(It.IsAny<CancellationToken>())).Returns(() =>
        {
            if (initialList)
            {
                initialList = false;
                calls.Add("list before creation");
                return Task.FromResult(Cursor());
            }

            calls.Add("list for verification");
            return scenario switch
            {
                "verification failure" => Task.FromException<IAsyncCursor<BsonDocument>>(new InvalidOperationException("sensitive payload")),
                "verification canceled" => Task.FromException<IAsyncCursor<BsonDocument>>(new OperationCanceledException("sensitive payload")),
                "mismatch" => Task.FromResult(Cursor(BucketIndex())),
                _ => Task.FromResult(Cursor(CompoundIndex(), BucketIndex()))
            };
        });
        _indexes.Setup(indexes => indexes.CreateManyAsync(
            It.IsAny<IEnumerable<CreateIndexModel<BsonDocument>>>(), It.IsAny<CancellationToken>())).Returns(() =>
        {
            calls.Add("create");
            return scenario switch
            {
                "creation failure" => Task.FromException<IEnumerable<string>>(new InvalidOperationException("sensitive payload")),
                "creation canceled" => Task.FromException<IEnumerable<string>>(new OperationCanceledException("sensitive payload")),
                _ => Task.FromResult<IEnumerable<string>>([CompoundName, BucketName])
            };
        });
        var service = new MigrationAndSeedService(Mock.Of<IServiceProvider>(), _logger);

        await service.InitializeJasperAsync(context, () => _database.Object, () =>
        {
            calls.Add("seed");
            return Task.CompletedTask;
        });

        string[] expected = scenario is "creation failure" or "creation canceled"
            ? ["list before creation", "create", "seed"]
            : ["list before creation", "create", "list for verification", "seed"];
        Assert.Equal(expected, calls);
        Assert.Equal(scenario == "success", _logger.Entries.Any(entry => entry.Message.Contains("reconciliation succeeded")));
        if (scenario == "advanced configuration")
        {
            var warning = Assert.Single(_logger.Entries);
            Assert.Equal(LogLevel.Warning, warning.Level);
            Assert.Contains($"{Collection}.{BucketName}", warning.Message);
            Assert.Contains("requires manual verification", warning.Message);
        }
        else if (scenario != "success")
        {
            var failure = Assert.Single(_logger.Entries, entry => entry.Level == LogLevel.Error);
            Assert.Null(failure.Exception);
            Assert.DoesNotContain("sensitive payload", failure.Message);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Verification_AcceptsCorrectIndexesAndIgnoresUnrelatedIndexes(bool explicitDefaults)
    {
        var bucket = BucketIndex();
        if (explicitDefaults)
        {
            bucket.Add("unique", false);
            bucket.Add("sparse", false);
            bucket["key"]["bucket"] = new BsonInt64(1);
        }

        var unrelated = new BsonDocument { { "name", "unmanaged" }, { "key", new BsonDocument("other", 1) }, { "sparse", true } };
        var id = new BsonDocument { { "name", "_id_" }, { "key", new BsonDocument("_id", 1) } };
        var snapshot = unrelated.DeepClone();

        Assert.True(await VerifyAsync(id, unrelated, CompoundIndex(), bucket));

        Assert.Empty(_logger.Entries);
        Assert.Equal(snapshot, unrelated);
        _indexes.Verify(indexes => indexes.ListAsync(It.IsAny<CancellationToken>()), Times.Once);
        _indexes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Verification_ReportsMissingInheritedIndexOnceEvenWhenAnotherNameHasItsKey()
    {
        var renamed = CompoundIndex();
        renamed["name"] = "another_name";

        Assert.False(await VerifyAsync(renamed, BucketIndex()));

        var issue = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, issue.Level);
        Assert.Contains($"{Collection}.{CompoundName} is missing", issue.Message);
    }

    [Theory]
    [InlineData("unique", "unique")]
    [InlineData("key field", "key fields, order or directions")]
    [InlineData("key order", "key fields, order or directions")]
    [InlineData("key direction", "key fields, order or directions")]
    [InlineData("sparse", "sparse")]
    [InlineData("partial", "partialFilterExpression")]
    [InlineData("ttl", "expireAfterSeconds")]
    public async Task Verification_ReportsConflictingDefinitions(string conflict, string category)
    {
        var index = CompoundIndex();
        switch (conflict)
        {
            case "unique": index["unique"] = false; break;
            case "key field": index["key"] = new BsonDocument { { "other", 1 }, { "rank", -1 } }; break;
            case "key order": index["key"] = new BsonDocument { { "rank", -1 }, { "stored_name", 1 } }; break;
            case "key direction": index["key"]["rank"] = 1; break;
            case "sparse": index["sparse"] = true; break;
            case "partial": index["partialFilterExpression"] = new BsonDocument("stored_name", "sensitive payload"); break;
            case "ttl": index["expireAfterSeconds"] = 0; break;
        }

        Assert.False(await VerifyAsync(index, BucketIndex()));

        var issue = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, issue.Level);
        Assert.Contains($"{Collection}.{CompoundName}", issue.Message);
        Assert.Contains(category, issue.Message);
        Assert.DoesNotContain("sensitive payload", issue.Message);
    }

    private async Task<bool> VerifyAsync(params BsonDocument[] documents)
    {
        _indexes.Setup(indexes => indexes.ListAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Cursor(documents));
        using var context = CreateContext();
        return await JasperMongoIndexes.VerifyAsync(context.GetService<IDesignTimeModel>().Model, _database.Object, _logger);
    }

    private IndexTestContext CreateContext(bool advanced = false)
    {
        var client = new Mock<IMongoClient>(MockBehavior.Strict);
        client.Setup(value => value.GetDatabase("index_tests", null)).Returns(_database.Object);
        var options = new DbContextOptionsBuilder().UseMongoDB(client.Object, "index_tests").Options;
        return advanced ? new AdvancedIndexTestContext(options) : new IndexTestContext(options);
    }

    private static BsonDocument CompoundIndex() => new()
    {
        { "name", CompoundName },
        { "key", new BsonDocument { { "stored_name", 1 }, { "rank", -1 } } },
        { "unique", true }
    };

    private static BsonDocument BucketIndex() => new() { { "name", BucketName }, { "key", new BsonDocument("bucket", 1) } };

    private static IAsyncCursor<BsonDocument> Cursor(params BsonDocument[] documents)
    {
        var cursor = new Mock<IAsyncCursor<BsonDocument>>();
        cursor.SetupGet(value => value.Current).Returns(documents);
        cursor.SetupSequence(value => value.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
        return cursor.Object;
    }

    private class IndexTestContext(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var entity = modelBuilder.Entity<Record>().ToCollection(Collection);
            entity.HasKey(value => value.Id);
            entity.Property(value => value.Name).HasElementName("stored_name");
            entity.Property(value => value.Rank).HasElementName("rank");
            entity.Property(value => value.Bucket).HasElementName("bucket");
            entity.HasIndex(value => new { value.Name, value.Rank }).IsDescending(false, true).IsUnique();
            entity.HasIndex(value => value.Bucket);
            modelBuilder.Entity<DerivedRecord>().HasBaseType<Record>();
        }
    }

    private sealed class AdvancedIndexTestContext(DbContextOptions options) : IndexTestContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<Record>().HasIndex(value => value.Bucket)
                .HasCreateIndexOptions(new CreateIndexOptions { Collation = new Collation("en") });
        }
    }

    private class Record
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; }
        public int Rank { get; set; }
        public string Bucket { get; set; }
    }

    private sealed class DerivedRecord : Record { }

    private sealed class RecordingLogger : ILogger<MigrationAndSeedService>
    {
        public List<(LogLevel Level, string Message, Exception Exception)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception), exception));
    }
}
