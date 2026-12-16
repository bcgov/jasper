using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Driver;
using Scv.Db.Contants;
using Scv.Db.Contexts;
using Scv.Db.Models;
using Scv.Models.UserArtifacts;

namespace Scv.Db.Repositories;

public interface IUserArtifactRepository : IRepositoryBase<UserArtifact>
{
    Task<IEnumerable<UserArtifact>> SearchAsync(SearchArtifactsCriteria criteria, string userId);
    Task<Annotation> UpsertAnnotationAsync(
        Annotation annotation,
        string userId,
        CancellationToken cancellationToken = default);
}

public class UserArtifactRepository(JasperDbContext context, IMongoDatabase mongoDb)
    : RepositoryBase<UserArtifact>(context, mongoDb), IUserArtifactRepository
{
    public async Task<IEnumerable<UserArtifact>> SearchAsync(SearchArtifactsCriteria criteria, string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var filter = BuildSearchFilter(criteria ?? new SearchArtifactsCriteria(), userId);
        var collection = _mongoDb.GetCollection<BsonDocument>(CollectionNameConstants.USER_ARTIFACTS);

        // The native driver is only used to match ids (EF Core can't translate Labels dictionary lookups);
        // EF Core materializes the entities so concrete type resolution stays in one place.
        var idDocuments = await collection
            .Find(filter)
            .Project(Builders<BsonDocument>.Projection.Include("_id"))
            .ToListAsync();
        var matchingIds = idDocuments.Select(d => d["_id"].ToString()).ToList();

        if (matchingIds.Count == 0)
        {
            return [];
        }

        return await _dbSet
            .AsNoTracking()
            .Where(a => matchingIds.Contains(a.Id) && a.Ent_UserId == userId)
            .ToListAsync();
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

        if (!string.IsNullOrWhiteSpace(criteria.DocumentId))
        {
            filter &= filterBuilder.Eq(nameof(Annotation.DocumentId), criteria.DocumentId);
        }

        if (!string.IsNullOrWhiteSpace(criteria.DocumentKey))
        {
            filter &= filterBuilder.Eq(nameof(Annotation.DocumentKey), criteria.DocumentKey);
        }

        if (!string.IsNullOrWhiteSpace(criteria.Content))
        {
            filter &= filterBuilder.Regex(
                nameof(Note.Content),
                new BsonRegularExpression(Regex.Escape(criteria.Content), "i"));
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

    public async Task<Annotation> UpsertAnnotationAsync(
        Annotation annotation,
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(annotation.DocumentKey);

        // Use the MongoDB driver here since EF Core does not support atomic upserts.
        var collection = _mongoDb.GetCollection<Annotation>(CollectionNameConstants.USER_ARTIFACTS);
        var now = DateTime.UtcNow;
        var filter = Builders<Annotation>.Filter.Eq(a => a.Ent_UserId, userId)
            & Builders<Annotation>.Filter.Eq(a => a.ArtifactType, ArtifactType.Annotation)
            & Builders<Annotation>.Filter.Eq(a => a.DocumentKey, annotation.DocumentKey);
        var update = Builders<Annotation>.Update
            .SetOnInsert(a => a.Id, ObjectId.GenerateNewId().ToString())
            .SetOnInsert(a => a.Ent_Dtm, now)
            .SetOnInsert(a => a.Ent_UserId, userId)
            .Set(a => a.ArtifactType, ArtifactType.Annotation)
            .Set(a => a.DocumentKey, annotation.DocumentKey)
            .Set(a => a.DocumentId, annotation.DocumentId)
            .Set(a => a.DocumentHash, annotation.DocumentHash)
            .Set(a => a.DocumentSourceDate, annotation.DocumentSourceDate)
            .Set(a => a.AnnotationData, annotation.AnnotationData)
            .Set(a => a.IsStale, annotation.IsStale)
            .Set(a => a.Labels, annotation.Labels)
            .Set(a => a.Upd_Dtm, now)
            .Set(a => a.Upd_UserId, userId)
            .Unset(a => a.DeletedDate)
            .Unset(a => a.DeletedByUserId);

        return await collection.FindOneAndUpdateAsync(
            filter,
            update,
            new FindOneAndUpdateOptions<Annotation>
            {
                IsUpsert = true,
                ReturnDocument = ReturnDocument.After
            },
            cancellationToken);
    }
}
