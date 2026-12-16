using System.Linq;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Metadata;
using Scv.Db.Contexts;
using Scv.Db.Models;
using Scv.Models.UserArtifacts;
using Xunit;

namespace tests.db.Contexts;

public class JasperDbContextTests
{
    [Fact]
    public void AnnotationDocumentKeyIndex_IsUniqueAndPartial()
    {
        var options = new DbContextOptionsBuilder<JasperDbContext>()
            .UseMongoDB("mongodb://localhost:27017", "jasper-model-tests")
            .Options;
        using var context = new JasperDbContext(options);

        var entityType = context.Model.FindEntityType(typeof(Annotation));
        entityType.Should().NotBeNull();
        var index = entityType
            .GetIndexes()
            .Single(i => i.Name == "ux_user_artifact_annotation_document_key");

        index.IsUnique.Should().BeTrue();
        index.Properties.Select(p => p.Name)
            .Should().Equal(nameof(UserArtifact.Ent_UserId), nameof(Annotation.DocumentKey));

        var createOptionsAnnotation = index.FindAnnotation(
            MongoAnnotationNames.CreateIndexOptions);
        createOptionsAnnotation.Should().NotBeNull();
        var createOptions = createOptionsAnnotation.Value
            .Should().BeOfType<CreateIndexOptions<Annotation>>().Subject;
        var serializer = BsonSerializer.SerializerRegistry.GetSerializer<Annotation>();
        var partialFilter = createOptions.PartialFilterExpression.Render(
            new RenderArgs<Annotation>(serializer, BsonSerializer.SerializerRegistry));

        partialFilter[nameof(UserArtifact.ArtifactType)].AsString
            .Should().Be(ArtifactType.Annotation.ToString());
        partialFilter[nameof(Annotation.DocumentKey)].AsBsonDocument["$gt"].AsString
            .Should().BeEmpty();
    }
}
