using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Scv.Db.Contants;
using Scv.Db.Contexts;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models.UserArtifacts;
using Xunit;

namespace tests.db.Repositories;

public class UserArtifactRepositoryTests
{
    private const string UserId = "user-1";

    private readonly Mock<IMongoDatabase> _database = new();
    private readonly Mock<IMongoCollection<BsonDocument>> _collection = new();
    private readonly Mock<IMongoCollection<Annotation>> _annotationCollection = new();
    private readonly UserArtifactTestDbContext _context;
    private readonly UserArtifactRepository _repository;
    private FilterDefinition<BsonDocument> _capturedFilter;

    public UserArtifactRepositoryTests()
    {
        _database
            .Setup(d => d.GetCollection<BsonDocument>(CollectionNameConstants.USER_ARTIFACTS, It.IsAny<MongoCollectionSettings>()))
            .Returns(_collection.Object);
        _database
            .Setup(d => d.GetCollection<Annotation>(CollectionNameConstants.USER_ARTIFACTS, It.IsAny<MongoCollectionSettings>()))
            .Returns(_annotationCollection.Object);

        var options = new DbContextOptionsBuilder<JasperDbContext>()
            .UseInMemoryDatabase($"user-artifact-repo-{Guid.NewGuid():N}")
            .Options;
        _context = new UserArtifactTestDbContext(options);
        _repository = new UserArtifactRepository(_context, _database.Object);
    }

    private void SetupFind(params BsonDocument[] documents)
    {
        var cursor = new Mock<IAsyncCursor<BsonDocument>>();
        cursor.SetupSequence(c => c.MoveNextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(true)
            .ReturnsAsync(false);
        cursor.SetupGet(c => c.Current).Returns(documents);

        _collection
            .Setup(c => c.FindAsync(
                It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<FindOptions<BsonDocument, BsonDocument>>(),
                It.IsAny<CancellationToken>()))
            .Callback<FilterDefinition<BsonDocument>, FindOptions<BsonDocument, BsonDocument>, CancellationToken>(
                (filter, _, _) => _capturedFilter = filter)
            .ReturnsAsync(cursor.Object);
    }

    private BsonDocument RenderedFilter() =>
        _capturedFilter.Render(new RenderArgs<BsonDocument>(
            BsonSerializer.SerializerRegistry.GetSerializer<BsonDocument>(),
            BsonSerializer.SerializerRegistry));

    private const string NoteId = "507f1f77bcf86cd799439011";
    private const string AnnotationId = "507f1f77bcf86cd799439012";

    private static BsonDocument IdDocument(string id) => new("_id", ObjectId.Parse(id));

    private async Task SeedAsync(params UserArtifact[] artifacts)
    {
        _context.Set<UserArtifact>().AddRange(artifacts);
        await _context.SaveChangesAsync();
    }

    private static Note CreateNote(string id = NoteId, string userId = UserId) => new()
    {
        Id = id,
        ArtifactType = ArtifactType.Note,
        Ent_UserId = userId,
        Content = "content",
        Tags = ["tag"]
    };

    private static Annotation CreateAnnotation() => new()
    {
        Id = AnnotationId,
        ArtifactType = ArtifactType.Annotation,
        Ent_UserId = UserId,
        DocumentKey = "civil-document:file-1:doc-1",
        DocumentId = "doc-1",
        DocumentHash = "hash-1",
        AnnotationData = "{}"
    };

    #region Filter

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SearchAsync_BlankUserId_ThrowsAndDoesNotQuery(string userId)
    {
        var act = () => _repository.SearchAsync(new SearchArtifactsCriteria(), userId);

        await act.Should().ThrowAsync<ArgumentException>();
        _collection.Verify(c => c.FindAsync(
            It.IsAny<FilterDefinition<BsonDocument>>(),
            It.IsAny<FindOptions<BsonDocument, BsonDocument>>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UpsertAnnotationAsync_UsesAuthenticatedUserAndDocumentKey()
    {
        FilterDefinition<Annotation> capturedFilter = null;
        UpdateDefinition<Annotation> capturedUpdate = null;
        CancellationToken capturedCancellationToken = default;
        var annotation = CreateAnnotation();
        annotation.AnnotationData = """{"annotations":[{"id":"new"}]}""";
        using var cancellationSource = new CancellationTokenSource();
        _annotationCollection
            .Setup(c => c.FindOneAndUpdateAsync(
                It.IsAny<FilterDefinition<Annotation>>(),
                It.IsAny<UpdateDefinition<Annotation>>(),
                It.IsAny<FindOneAndUpdateOptions<Annotation, Annotation>>(),
                It.IsAny<CancellationToken>()))
            .Callback<FilterDefinition<Annotation>, UpdateDefinition<Annotation>, FindOneAndUpdateOptions<Annotation, Annotation>, CancellationToken>(
                (filter, update, _, cancellationToken) =>
                {
                    capturedFilter = filter;
                    capturedUpdate = update;
                    capturedCancellationToken = cancellationToken;
                })
            .ReturnsAsync(annotation);

        var result = await _repository.UpsertAnnotationAsync(
            annotation,
            UserId,
            cancellationSource.Token);

        result.Should().BeSameAs(annotation);
        capturedCancellationToken.Should().Be(cancellationSource.Token);
        var serializer = BsonSerializer.SerializerRegistry.GetSerializer<Annotation>();
        var args = new RenderArgs<Annotation>(serializer, BsonSerializer.SerializerRegistry);
        var renderedFilter = capturedFilter.Render(args);
        renderedFilter[nameof(UserArtifact.Ent_UserId)].AsString.Should().Be(UserId);
        renderedFilter[nameof(UserArtifact.ArtifactType)].AsString.Should().Be("Annotation");
        renderedFilter[nameof(Annotation.DocumentKey)].AsString.Should().Be(annotation.DocumentKey);
        var renderedUpdate = capturedUpdate.Render(args);
        renderedUpdate["$set"][nameof(Annotation.AnnotationData)].AsString
            .Should().Be(annotation.AnnotationData);
        renderedUpdate["$set"][nameof(Annotation.DocumentKey)].AsString
            .Should().Be(annotation.DocumentKey);
        var insertedId = renderedUpdate["$setOnInsert"]["_id"].AsObjectId;
        insertedId.ToString().Should().NotBe(annotation.Id);
    }

    [Fact]
    public async Task SearchAsync_NullCriteria_FiltersByUserAndExcludesDeleted()
    {
        SetupFind();

        await _repository.SearchAsync(null, UserId);

        var filter = RenderedFilter();
        filter[nameof(UserArtifact.Ent_UserId)].AsString.Should().Be(UserId);
        filter[nameof(UserArtifact.DeletedDate)].Should().Be(BsonNull.Value);
        filter.ElementCount.Should().Be(2);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a.b")]
    [InlineData("$where")]
    [InlineData("unknownKey")]
    public async Task SearchAsync_InvalidLabelKey_ThrowsAndDoesNotQuery(string key)
    {
        var criteria = new SearchArtifactsCriteria
        {
            LabelMatches = new Dictionary<string, string> { [key] = "value" }
        };

        var act = () => _repository.SearchAsync(criteria, UserId);

        await act.Should().ThrowAsync<ArgumentException>();
        _collection.Verify(c => c.FindAsync(
            It.IsAny<FilterDefinition<BsonDocument>>(),
            It.IsAny<FindOptions<BsonDocument, BsonDocument>>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SearchAsync_IncludeDeleted_DoesNotFilterOnDeletedDate()
    {
        SetupFind();

        await _repository.SearchAsync(new SearchArtifactsCriteria { IncludeDeleted = true }, UserId);

        var filter = RenderedFilter();
        filter.Contains(nameof(UserArtifact.DeletedDate)).Should().BeFalse();
        filter[nameof(UserArtifact.Ent_UserId)].AsString.Should().Be(UserId);
    }

    [Theory]
    [InlineData(ArtifactType.Note, "Note")]
    [InlineData(ArtifactType.Annotation, "Annotation")]
    public async Task SearchAsync_ArtifactType_FiltersByTypeName(ArtifactType type, string expected)
    {
        SetupFind();

        await _repository.SearchAsync(new SearchArtifactsCriteria { ArtifactType = type }, UserId);

        RenderedFilter()[nameof(UserArtifact.ArtifactType)].AsString.Should().Be(expected);
    }

    [Fact]
    public async Task SearchAsync_NoArtifactType_DoesNotFilterOnType()
    {
        SetupFind();

        await _repository.SearchAsync(new SearchArtifactsCriteria(), UserId);

        RenderedFilter().Contains(nameof(UserArtifact.ArtifactType)).Should().BeFalse();
    }

    [Fact]
    public async Task SearchAsync_LabelMatches_FiltersOnEachLabelKey()
    {
        SetupFind();
        var criteria = new SearchArtifactsCriteria
        {
            LabelMatches = new Dictionary<string, string>
            {
                [LabelConstants.JUDGE_ID] = "123",
                [LabelConstants.PHYSICAL_FILE_ID] = "456"
            }
        };

        await _repository.SearchAsync(criteria, UserId);

        var filter = RenderedFilter();
        filter[$"{nameof(UserArtifact.Labels)}.{LabelConstants.JUDGE_ID}"].AsString.Should().Be("123");
        filter[$"{nameof(UserArtifact.Labels)}.{LabelConstants.PHYSICAL_FILE_ID}"].AsString.Should().Be("456");
    }

    [Fact]
    public async Task SearchAsync_Tags_FiltersWithAnyIn()
    {
        SetupFind();

        await _repository.SearchAsync(new SearchArtifactsCriteria { Tags = ["a", "b"] }, UserId);

        var tags = RenderedFilter()[nameof(Note.Tags)].AsBsonDocument["$in"].AsBsonArray;
        tags.Select(t => t.AsString).Should().Equal("a", "b");
    }

    [Fact]
    public async Task SearchAsync_EmptyTags_DoesNotFilterOnTags()
    {
        SetupFind();

        await _repository.SearchAsync(new SearchArtifactsCriteria { Tags = [] }, UserId);

        RenderedFilter().Contains(nameof(Note.Tags)).Should().BeFalse();
    }

    [Fact]
    public async Task SearchAsync_DocumentId_FiltersAnnotations()
    {
        SetupFind();

        await _repository.SearchAsync(new SearchArtifactsCriteria
        {
            ArtifactType = ArtifactType.Annotation,
            DocumentId = "doc-1"
        }, UserId);

        RenderedFilter()[nameof(Annotation.DocumentId)].AsString.Should().Be("doc-1");
    }

    [Fact]
    public async Task SearchAsync_DocumentKey_FiltersAnnotations()
    {
        SetupFind();

        await _repository.SearchAsync(new SearchArtifactsCriteria
        {
            ArtifactType = ArtifactType.Annotation,
            DocumentKey = "civil-document:file-1:doc-1"
        }, UserId);

        RenderedFilter()[nameof(Annotation.DocumentKey)].AsString
            .Should().Be("civil-document:file-1:doc-1");
    }

    [Fact]
    public async Task SearchAsync_Content_FiltersNotesByCaseInsensitiveContains()
    {
        SetupFind();

        await _repository.SearchAsync(new SearchArtifactsCriteria
        {
            ArtifactType = ArtifactType.Note,
            Content = "note.* content"
        }, UserId);

        var content = RenderedFilter()[nameof(Note.Content)].AsBsonRegularExpression;
        content.Pattern.Should().Be(System.Text.RegularExpressions.Regex.Escape("note.* content"));
        content.Options.Should().Be("i");
    }

    [Fact]
    public async Task SearchAsync_DateRanges_FiltersWithInclusiveBounds()
    {
        SetupFind();
        var createdAfter = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var createdBefore = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var updatedAfter = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var updatedBefore = new DateTime(2025, 4, 1, 0, 0, 0, DateTimeKind.Utc);

        await _repository.SearchAsync(new SearchArtifactsCriteria
        {
            CreatedAfter = createdAfter,
            CreatedBefore = createdBefore,
            UpdatedAfter = updatedAfter,
            UpdatedBefore = updatedBefore
        }, UserId);

        var filter = RenderedFilter();
        var created = filter[nameof(UserArtifact.Ent_Dtm)].AsBsonDocument;
        created["$gte"].ToUniversalTime().Should().Be(createdAfter);
        created["$lte"].ToUniversalTime().Should().Be(createdBefore);
        var updated = filter[nameof(UserArtifact.Upd_Dtm)].AsBsonDocument;
        updated["$gte"].ToUniversalTime().Should().Be(updatedAfter);
        updated["$lte"].ToUniversalTime().Should().Be(updatedBefore);
    }

    [Fact]
    public async Task SearchAsync_NoDates_DoesNotFilterOnDates()
    {
        SetupFind();

        await _repository.SearchAsync(new SearchArtifactsCriteria(), UserId);

        var filter = RenderedFilter();
        filter.Contains(nameof(UserArtifact.Ent_Dtm)).Should().BeFalse();
        filter.Contains(nameof(UserArtifact.Upd_Dtm)).Should().BeFalse();
    }

    #endregion

    #region Materialization

    [Fact]
    public async Task SearchAsync_NoDocuments_ReturnsEmpty()
    {
        SetupFind();
        await SeedAsync(CreateNote());

        var result = await _repository.SearchAsync(new SearchArtifactsCriteria(), UserId);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_ProjectsOnlyIds()
    {
        SetupFind();
        FindOptions<BsonDocument, BsonDocument> captured = null;
        _collection
            .Setup(c => c.FindAsync(
                It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<FindOptions<BsonDocument, BsonDocument>>(),
                It.IsAny<CancellationToken>()))
            .Callback<FilterDefinition<BsonDocument>, FindOptions<BsonDocument, BsonDocument>, CancellationToken>(
                (_, options, _) => captured = options)
            .ReturnsAsync(Mock.Of<IAsyncCursor<BsonDocument>>());

        await _repository.SearchAsync(new SearchArtifactsCriteria(), UserId);

        captured.Should().NotBeNull();
        var projection = captured.Projection.Render(new RenderArgs<BsonDocument>(
            BsonSerializer.SerializerRegistry.GetSerializer<BsonDocument>(),
            BsonSerializer.SerializerRegistry)).Document;
        projection.ElementCount.Should().Be(1);
        projection.Contains("_id").Should().BeTrue();
    }

    [Fact]
    public async Task SearchAsync_MaterializesMatchingIdsAsConcreteTypes()
    {
        SetupFind(IdDocument(NoteId), IdDocument(AnnotationId));
        await SeedAsync(CreateNote(), CreateAnnotation());

        var result = (await _repository.SearchAsync(new SearchArtifactsCriteria(), UserId)).ToList();

        result.Should().HaveCount(2);
        var note = result.Single(a => a.Id == NoteId).Should().BeOfType<Note>().Subject;
        note.ArtifactType.Should().Be(ArtifactType.Note);
        note.Content.Should().Be("content");
        note.Tags.Should().Equal("tag");
        var annotation = result.Single(a => a.Id == AnnotationId).Should().BeOfType<Annotation>().Subject;
        annotation.ArtifactType.Should().Be(ArtifactType.Annotation);
        annotation.DocumentId.Should().Be("doc-1");
        annotation.DocumentHash.Should().Be("hash-1");
    }

    [Fact]
    public async Task SearchAsync_ExcludesArtifactsNotMatchedByMongo()
    {
        SetupFind(IdDocument(NoteId));
        await SeedAsync(CreateNote(), CreateAnnotation());

        var result = await _repository.SearchAsync(new SearchArtifactsCriteria(), UserId);

        result.Should().ContainSingle().Which.Id.Should().Be(NoteId);
    }

    [Fact]
    public async Task SearchAsync_DoesNotReturnOtherUsersArtifacts()
    {
        SetupFind(IdDocument(NoteId));
        await SeedAsync(CreateNote(userId: "other-user"));

        var result = await _repository.SearchAsync(new SearchArtifactsCriteria(), UserId);

        result.Should().BeEmpty();
    }

    #endregion
}

// Builds a model with only UserArtifact; the full model's Dictionary labels are not mappable by the in-memory provider.
internal sealed class UserArtifactTestDbContext(DbContextOptions<JasperDbContext> options)
    : JasperDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Ignore<Permission>();
        modelBuilder.Ignore<Role>();
        modelBuilder.Ignore<RoleAlias>();
        modelBuilder.Ignore<Group>();
        modelBuilder.Ignore<GroupAlias>();
        modelBuilder.Ignore<User>();
        modelBuilder.Ignore<Binder>();
        modelBuilder.Ignore<DocumentCategory>();
        modelBuilder.Ignore<Case>();
        modelBuilder.Ignore<Constant>();
        modelBuilder.Ignore<QuickLink>();
        modelBuilder.Ignore<Order>();
        modelBuilder.Ignore<EmailTemplate>();
        modelBuilder.Ignore<CourtLocation>();
        modelBuilder.Ignore<AppDocument>();
        modelBuilder.Entity<UserArtifact>(ua =>
        {
            ua.HasKey(a => a.Id);
            ua.Ignore(a => a.Labels);
        });
        modelBuilder.Entity<Note>();
        modelBuilder.Entity<Annotation>();
    }
}
