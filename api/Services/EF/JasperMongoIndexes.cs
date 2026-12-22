using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;

namespace Scv.Api.Services.EF;

internal static class JasperMongoIndexes
{
    internal static async Task ReconcileAsync(DbContext context, Func<IMongoDatabase> getDatabase, ILogger logger)
    {
        var operation = "creation";
        try
        {
            await context.Database.CreateMissingIndexesAsync();
            operation = "verification";

            if (await VerifyAsync(context.GetService<IDesignTimeModel>().Model, getDatabase(), logger))
            {
                logger.LogInformation("JASPER MongoDB index reconciliation succeeded for the catalog definitions checked.");
            }
        }
        catch (Exception ex)
        {
            LogFailure(logger, operation, ex);
        }
    }

    internal static async Task<bool> VerifyAsync(IModel model, IMongoDatabase database, ILogger logger)
    {
        var indexesByCollection = model.GetEntityTypes()
            .SelectMany(entity => entity.GetDeclaredIndexes())
            .GroupBy(index => index.DeclaringEntityType.GetDocumentRoot().GetCollectionName());
        var verified = true;

        foreach (var group in indexesByCollection)
        {
            try
            {
                using var cursor = await database.GetCollection<BsonDocument>(group.Key).Indexes.ListAsync();
                var existing = await cursor.ToListAsync();
                foreach (var index in group)
                {
                    verified &= VerifyIndex(index, group.Key, existing, logger);
                }
            }
            catch (Exception ex)
            {
                LogFailure(logger, "verification", ex, group.Key, string.Join(", ", group.Select(index => index.Name)));
                verified = false;
            }
        }

        return verified;
    }

    private static bool VerifyIndex(IIndex index, string collection, List<BsonDocument> existing, ILogger logger)
    {
        var entity = index.DeclaringEntityType;
        if (index.Name == null || index.GetVectorIndexOptions().HasValue
            || index.FindAnnotation(MongoAnnotationNames.CreateIndexOptions) != null
            || (entity.IsDocumentRoot() && entity.FindOwnership() != null))
        {
            logger.LogWarning("JASPER MongoDB index {Collection}.{Index} uses a configuration that requires manual verification.",
                collection, index.Name ?? "(unnamed)");
            return false;
        }

        var name = new BsonString(index.Name);
        var actual = existing.FirstOrDefault(spec => spec.GetValue("name", BsonNull.Value).Equals(name));
        if (actual == null)
        {
            logger.LogError("JASPER MongoDB index {Collection}.{Index} is missing. Check the collection's indexes and resolve any creation errors.",
                collection, index.Name);
            return false;
        }

        var path = entity.GetDocumentPath();
        var descending = index.IsDescending;
        var key = index.Properties.Select((property, position) => new BsonElement(
            string.Join('.', path.Append(property.GetElementName())),
            descending != null && (descending.Count == 0 || descending[position]) ? -1 : 1));

        var mismatches = new List<string>();
        if (actual.GetValue("key", BsonNull.Value) is not BsonDocument actualKey
            || actualKey.ElementCount != index.Properties.Count
            || !key.Zip(actualKey.Elements).All(pair => pair.First.Name == pair.Second.Name
                && pair.Second.Value.IsNumeric && pair.Second.Value.CompareTo(pair.First.Value) == 0))
        {
            mismatches.Add("key fields, order or directions");
        }

        if (!actual.GetValue("unique", BsonBoolean.False).Equals(index.IsUnique ? BsonBoolean.True : BsonBoolean.False))
            mismatches.Add("unique");
        if (!actual.GetValue("sparse", BsonBoolean.False).Equals(BsonBoolean.False)) mismatches.Add("sparse");
        if (actual.Contains("partialFilterExpression")) mismatches.Add("partialFilterExpression");
        if (actual.Contains("expireAfterSeconds")) mismatches.Add("expireAfterSeconds");

        if (mismatches.Count == 0) return true;

        logger.LogError("JASPER MongoDB index {Collection}.{Index} conflicts with the EF model ({Mismatches}). Review the index definition and plan a database operation to resolve it.",
            collection, index.Name, string.Join(", ", mismatches));
        return false;
    }

    private static void LogFailure(ILogger logger, string operation, Exception error, string collection = null, string indexes = null)
    {
        var commandError = error as MongoCommandException;
        // Use catalog identifiers from the command without logging its contents or the server's error payload.
        if (commandError?.Command is { } command)
        {
            var collectionName = command.GetValue("createIndexes", command.GetValue("listIndexes", BsonNull.Value));
            if (collectionName is BsonString name) collection ??= name.Value;

            if (command.GetValue("indexes", BsonNull.Value) is BsonArray specs)
            {
                indexes ??= string.Join(", ", specs.OfType<BsonDocument>()
                    .Select(spec => spec.GetValue("name", BsonNull.Value)).OfType<BsonString>().Select(indexName => indexName.Value));
            }
        }

        logger.LogError("JASPER MongoDB index {Operation} failed for collection {Collection}, indexes {Indexes} ({ErrorType}, MongoDB code {MongoCode}). Check database permissions, connectivity, index definitions and existing data. Seeding will continue.",
            operation, collection ?? "(unknown)", indexes ?? "(unknown)", error.GetType().Name, commandError?.Code);
    }
}
