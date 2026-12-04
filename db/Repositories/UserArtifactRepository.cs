using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
        var filter = BuildSearchFilter(criteria ?? new SearchArtifactsCriteria(), userId);

        return await FindAsync(CollectionNameConstants.USER_ARTIFACTS, filter);
    }

    private static FilterDefinition<UserArtifact> BuildSearchFilter(SearchArtifactsCriteria criteria, string userId)
    {
        var filterBuilder = Builders<UserArtifact>.Filter;
        var filter = filterBuilder.Eq(a => a.Ent_UserId, userId);

        if (!criteria.IncludeDeleted)
        {
            filter &= filterBuilder.Eq(a => a.DeletedDate, null);
        }

        if (criteria.ArtifactType.HasValue)
        {
            filter &= filterBuilder.Eq("ArtifactType", criteria.ArtifactType.Value.ToString());
        }

        if (criteria.LabelMatches?.Count > 0)
        {
            filter = criteria.LabelMatches.Aggregate(
                filter,
                (current, label) => current & filterBuilder.Eq($"Labels.{label.Key}", label.Value));
        }

        if (criteria.Tags?.Count > 0)
        {
            filter &= filterBuilder.AnyIn("Tags", criteria.Tags);
        }

        if (criteria.CreatedAfter.HasValue)
        {
            filter &= filterBuilder.Gte(a => a.Ent_Dtm, criteria.CreatedAfter.Value);
        }

        if (criteria.CreatedBefore.HasValue)
        {
            filter &= filterBuilder.Lte(a => a.Ent_Dtm, criteria.CreatedBefore.Value);
        }

        if (criteria.UpdatedAfter.HasValue)
        {
            filter &= filterBuilder.Gte(a => a.Upd_Dtm, criteria.UpdatedAfter.Value);
        }

        if (criteria.UpdatedBefore.HasValue)
        {
            filter &= filterBuilder.Lte(a => a.Upd_Dtm, criteria.UpdatedBefore.Value);
        }

        return filter;
    }
}
