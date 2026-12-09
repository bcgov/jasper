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
    private readonly UserArtifactRepository _repository;
    private FilterDefinition<BsonDocument> _capturedFilter;

    public UserArtifactRepositoryTests()
    {
        _database
            .Setup(d => d.GetCollection<BsonDocument>(CollectionNameConstants.USER_ARTIFACTS, It.IsAny<MongoCollectionSettings>()))
            .Returns(_collection.Object);

        var options = new DbContextOptionsBuilder<JasperDbContext>()
            .UseInMemoryDatabase($"user-artifact-repo-{Guid.NewGuid():N}")
            .Options;
        var context = new UserArtifactTestDbContext(options);
        _repository = new UserArtifactRepository(context, _database.Object);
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

    private static BsonDocument CreateNoteDocument(string id = null) => new()
    {
        { "_id", ObjectId.Parse(id ?? "507f1f77bcf86cd799439011") },
        { nameof(UserArtifact.ArtifactType), "Note" },
        { nameof(UserArtifact.Ent_UserId), UserId },
        { nameof(UserArtifact.Ent_Dtm), new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
        { nameof(UserArtifact.Upd_Dtm), new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc) },
        { nameof(UserArtifact.Labels), new BsonDocument("caseId", "123") },
        { nameof(Note.Content), "content" },
        { nameof(Note.Tags), new BsonArray(new[] { "tag" }) }
    };

    private static BsonDocument CreateAnnotationDocument() => new()
    {
        { "_id", ObjectId.Parse("507f1f77bcf86cd799439012") },
        { nameof(UserArtifact.ArtifactType), "Annotation" },
        { nameof(UserArtifact.Ent_UserId), UserId },
        { nameof(UserArtifact.Ent_Dtm), new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
        { nameof(UserArtifact.Upd_Dtm), new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc) },
        { nameof(Annotation.DocumentId), "doc-1" },
        { nameof(Annotation.DocumentHash), "hash-1" },
        { nameof(Annotation.AnnotationData), "{}" }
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

    #region Deserialization

    [Fact]
    public async Task SearchAsync_NoDocuments_ReturnsEmpty()
    {
        SetupFind();

        var result = await _repository.SearchAsync(new SearchArtifactsCriteria(), UserId);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_DeserializesDocumentsToConcreteTypes()
    {
        SetupFind(CreateNoteDocument(), CreateAnnotationDocument());

        var result = (await _repository.SearchAsync(new SearchArtifactsCriteria(), UserId)).ToList();

        result.Should().HaveCount(2);
        var note = result[0].Should().BeOfType<Note>().Subject;
        note.Id.Should().Be("507f1f77bcf86cd799439011");
        note.ArtifactType.Should().Be(ArtifactType.Note);
        note.Ent_UserId.Should().Be(UserId);
        note.Content.Should().Be("content");
        note.Tags.Should().Equal("tag");
        note.Labels.Should().Contain("caseId", "123");
        var annotation = result[1].Should().BeOfType<Annotation>().Subject;
        annotation.ArtifactType.Should().Be(ArtifactType.Annotation);
        annotation.DocumentId.Should().Be("doc-1");
        annotation.DocumentHash.Should().Be("hash-1");
    }

    [Fact]
    public async Task SearchAsync_MissingArtifactType_ThrowsFormatException()
    {
        var document = CreateNoteDocument();
        document.Remove(nameof(UserArtifact.ArtifactType));
        SetupFind(document);

        var act = () => _repository.SearchAsync(new SearchArtifactsCriteria(), UserId);

        await act.Should().ThrowAsync<FormatException>().WithMessage("*has no valid artifact type*");
    }

    [Fact]
    public async Task SearchAsync_NonStringArtifactType_ThrowsFormatException()
    {
        var document = CreateNoteDocument();
        document[nameof(UserArtifact.ArtifactType)] = 1;
        SetupFind(document);

        var act = () => _repository.SearchAsync(new SearchArtifactsCriteria(), UserId);

        await act.Should().ThrowAsync<FormatException>().WithMessage("*has no valid artifact type*");
    }

    [Fact]
    public async Task SearchAsync_UnsupportedArtifactType_ThrowsFormatException()
    {
        var document = CreateNoteDocument();
        document[nameof(UserArtifact.ArtifactType)] = "Bookmark";
        SetupFind(document);

        var act = () => _repository.SearchAsync(new SearchArtifactsCriteria(), UserId);

        await act.Should().ThrowAsync<FormatException>().WithMessage("*unsupported artifact type 'Bookmark'*");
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
