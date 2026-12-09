using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Scv.Db.Contants;
using Scv.Db.Contexts;
using Scv.Db.Models;
using Scv.Models.UserArtifacts;

namespace Scv.Db.Repositories;

public interface IUserArtifactRepository : IRepositoryBase<UserArtifact>
{
    Task<IEnumerable<UserArtifact>> SearchAsync(SearchArtifactsCriteria criteria, string userId);
}

public class UserArtifactRepository(JasperDbContext context, IMongoDatabase mongoDb)
    : RepositoryBase<UserArtifact>(context, mongoDb), IUserArtifactRepository
{
    public async Task<IEnumerable<UserArtifact>> SearchAsync(SearchArtifactsCriteria criteria, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var filter = BuildSearchFilter(criteria ?? new SearchArtifactsCriteria(), userId);
        var collection = _mongoDb.GetCollection<BsonDocument>(CollectionNameConstants.USER_ARTIFACTS);
        var documents = await collection.Find(filter).ToListAsync();

        return documents.Select(DeserializeArtifact).ToList();
    }

    private static FilterDefinition<BsonDocument> BuildSearchFilter(SearchArtifactsCriteria criteria, string userId)
    {
        var filterBuilder = Builders<BsonDocument>.Filter;
        var filter = filterBuilder.Eq(nameof(UserArtifact.Ent_UserId), userId);

        if (!criteria.IncludeDeleted)
        {
            filter &= filterBuilder.Eq(nameof(UserArtifact.DeletedDate), BsonNull.Value);
        }

        if (criteria.ArtifactType.HasValue)
        {
            filter &= filterBuilder.Eq(nameof(UserArtifact.ArtifactType), criteria.ArtifactType.Value.ToString());
        }

        if (criteria.LabelMatches?.Count > 0)
        {
            foreach (var (key, value) in criteria.LabelMatches)
            {
                // The field path is taken from the known keys, never from the request.
                var knownKey = LabelConstants.AllKeys.FirstOrDefault(k => k == key)
                    ?? throw new ArgumentException("Unsupported label key.", nameof(criteria));

                filter &= filterBuilder.Eq($"{nameof(UserArtifact.Labels)}.{knownKey}", value);
            }
        }

        if (criteria.Tags?.Count > 0)
        {
            filter &= filterBuilder.AnyIn<string>(nameof(Note.Tags), criteria.Tags);
        }

        if (criteria.CreatedAfter.HasValue)
        {
            filter &= filterBuilder.Gte(nameof(UserArtifact.Ent_Dtm), criteria.CreatedAfter.Value);
        }

        if (criteria.CreatedBefore.HasValue)
        {
            filter &= filterBuilder.Lte(nameof(UserArtifact.Ent_Dtm), criteria.CreatedBefore.Value);
        }

        if (criteria.UpdatedAfter.HasValue)
        {
            filter &= filterBuilder.Gte(nameof(UserArtifact.Upd_Dtm), criteria.UpdatedAfter.Value);
        }

        if (criteria.UpdatedBefore.HasValue)
        {
            filter &= filterBuilder.Lte(nameof(UserArtifact.Upd_Dtm), criteria.UpdatedBefore.Value);
        }

        return filter;
    }

    private static UserArtifact DeserializeArtifact(BsonDocument document)
    {
        if (!document.TryGetValue(nameof(UserArtifact.ArtifactType), out var value) || !value.IsString)
        {
            throw new FormatException($"User artifact '{document.GetValue("_id", "unknown")}' has no valid artifact type.");
        }

        return value.AsString switch
        {
            nameof(ArtifactType.Note) => BsonSerializer.Deserialize<Note>(document),
            nameof(ArtifactType.Annotation) => BsonSerializer.Deserialize<Annotation>(document),
            _ => throw new FormatException(
                $"User artifact '{document.GetValue("_id", "unknown")}' has unsupported artifact type '{value.AsString}'.")
        };
    }
}
