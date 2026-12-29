using System;
using System.Linq;
using System.Threading.Tasks;
using Mapster;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Driver;
using Scv.Api.Infrastructure.Mappings;
using Scv.Db.Contants;
using Scv.Db.Contexts;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models.Order;
using Xunit;

namespace tests.db.Repositories;

public class StructuredOrderMongoTests
{
    [StructuredOrderMongoFact]
    public async Task OrderRepository_PreservesEmbeddedReviewAcrossUpdatesAndClearsItAfterSubmission()
    {
        Assert.True(int.TryParse(Environment.GetEnvironmentVariable(StructuredOrderMongoFactAttribute.PortVariable), out var port)
            && port is > 0 and <= 65535, $"Set {StructuredOrderMongoFactAttribute.PortVariable} to a dedicated local test MongoDB port.");
        var client = new MongoClient(new MongoClientSettings
        {
            Server = new MongoServerAddress("127.0.0.1", port),
            DirectConnection = true,
            ServerSelectionTimeout = TimeSpan.FromSeconds(5)
        });
        var database = client.GetDatabase($"jasper_structured_order_test_{Guid.NewGuid():N}");
        var options = new DbContextOptionsBuilder<JasperDbContext>().UseMongoDB(client, database.DatabaseNamespace.DatabaseName).Options;
        var collection = database.GetCollection<BsonDocument>(CollectionNameConstants.ORDERS);
        var config = new TypeAdapterConfig();
        OrderMapping.Register(config);

        JasperDbContext CreateContext()
        {
            var context = new JasperDbContext(options);
            context.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;
            return context;
        }

        var order = new Order
        {
            Status = OrderStatus.Pending,
            OrderRequest = new()
            {
                Referral = new() { CourtListTypeCd = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE }
            }
        };
        var filter = Builders<BsonDocument>.Filter.Eq("_id", ObjectId.Parse(order.Id));

        try
        {
            await using (var context = CreateContext())
            {
                await new RepositoryBase<Order>(context, database).AddAsync(order);
            }

            await collection.UpdateOneAsync(filter, Builders<BsonDocument>.Update.Unset(nameof(Order.DeskOrderDetails)));

            await using (var context = CreateContext())
            {
                var repo = new RepositoryBase<Order>(context, database);
                var entity = await repo.GetByIdAsync(order.Id);
                var dto = entity.Adapt<OrderDto>(config);
                Assert.Null(dto.DeskOrderDetails);
                dto.Status = OrderStatus.OrderMade;
                dto.Comments = "For Registry.";
                dto.DeskOrderDetails = new()
                {
                    ReasonsForRejection = "Reasons.",
                    Directions = "Directions.",
                    IsClerkToSign = true,
                    OrderTerms =
                    [
                        new() { Text = "First.\n1. Item.", SequenceNumber = 1, DisplaySortNumber = 1 },
                        new() { Text = "Second.", SequenceNumber = 2, DisplaySortNumber = 2 }
                    ]
                };
                dto.Adapt(entity, config);
                await repo.UpdateAsync(entity);
            }

            await using (var context = CreateContext())
            {
                var repo = new RepositoryBase<Order>(context, database);
                var entity = await repo.GetByIdAsync(order.Id);
                var dto = entity.Adapt<OrderDto>(config);
                Assert.Equal("For Registry.", dto.Comments);
                Assert.True(dto.DeskOrderDetails!.IsClerkToSign);
                Assert.Equal("Reasons.", dto.DeskOrderDetails.ReasonsForRejection);
                Assert.Equal("Directions.", dto.DeskOrderDetails.Directions);
                Assert.Equal(new[] { ("First.\n1. Item.", 1, 1), ("Second.", 2, 2) },
                    dto.DeskOrderDetails.OrderTerms.Select(term => (term.Text, term.SequenceNumber, term.DisplaySortNumber)));

                dto.SubmitStatus = SubmitStatus.Error;
                dto.Adapt(entity, config);
                await repo.UpdateAsync(entity);
            }

            await using (var context = CreateContext())
            {
                var repo = new RepositoryBase<Order>(context, database);
                var entity = await repo.GetByIdAsync(order.Id);
                var dto = entity.Adapt<OrderDto>(config);
                Assert.Equal(SubmitStatus.Error, dto.SubmitStatus);
                Assert.Equal("For Registry.", dto.Comments);
                Assert.Equal(new[] { "First.\n1. Item.", "Second." }, dto.DeskOrderDetails!.OrderTerms.Select(term => term.Text));

                dto.SubmitStatus = SubmitStatus.Submitted;
                dto.Comments = null;
                dto.DeskOrderDetails = null;
                dto.Adapt(entity, config);
                await repo.UpdateAsync(entity);
            }

            var stored = await collection.Find(filter).SingleAsync();
            Assert.True(stored.GetValue(nameof(Order.DeskOrderDetails), BsonNull.Value).IsBsonNull);
            Assert.True(stored.GetValue(nameof(Order.Comments), BsonNull.Value).IsBsonNull);
        }
        finally
        {
            await client.DropDatabaseAsync(database.DatabaseNamespace.DatabaseName);
        }
    }

    private sealed class StructuredOrderMongoFactAttribute : FactAttribute
    {
        internal const string PortVariable = "JASPER_STRUCTURED_ORDER_TEST_MONGO_PORT";

        public StructuredOrderMongoFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PortVariable)))
            {
                Skip = $"Set {PortVariable} to opt in using a dedicated local test MongoDB.";
            }
        }
    }
}
