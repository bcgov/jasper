using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bogus;
using DARSCommon.Clients.LogNotesServices;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Scv.Api.Controllers;
using Scv.Api.Infrastructure.Mappings;
using Scv.Api.Infrastructure.Middleware;
using Scv.Api.Services;
using Scv.Api.Services.Files;
using Scv.Api.Validators.Dars;
using Scv.Models.Dars;
using Xunit;
using Transcripts = DARSCommon.Clients.TranscriptsServices;

namespace tests.api.Services;

public class DarsServiceTests : ServiceTestBase
{
    private readonly Mock<IConfiguration> _mockConfig;
    private readonly Mock<ILogger<DarsService>> _mockLogger;
    private readonly Faker _faker;
    private readonly IMapper _mapper;

    public DarsServiceTests()
    {
        _faker = new Faker();
        _mockConfig = new Mock<IConfiguration>();

        var mockDarsSection = new Mock<IConfigurationSection>();
        mockDarsSection.Setup(s => s.Value).Returns("https://logsheet.example.com");
        _mockConfig.Setup(c => c.GetSection("DARS:LogsheetUrl")).Returns(mockDarsSection.Object);

        var mockSection = new Mock<IConfigurationSection>();
        mockSection.Setup(s => s.Value).Returns(_faker.Random.Number().ToString());
        _mockConfig.Setup(c => c.GetSection("Caching:LocationExpiryMinutes")).Returns(mockSection.Object);

        _mockLogger = new Mock<ILogger<DarsService>>();

        var config = new TypeAdapterConfig();
        config.Apply(new DarsMapping());
        config.Apply(new LocationMapping());
        _mapper = new Mapper(config);
    }

    private (DarsService DarsService,
        Mock<LogNotesServicesClient> MockLogNotesClient,
        Mock<DARSCommon.Clients.TranscriptsServices.TranscriptsServicesClient> MockTranscriptsClient
    ) SetupDarsService(
        ICollection<Lognotes> darsResults)
    {
        var mockLogNotesClient = new Mock<LogNotesServicesClient>(MockBehavior.Strict, this.HttpClient);
        mockLogNotesClient
            .Setup(c => c.GetBaseAsync(
                It.IsAny<string>(),  // region
                It.IsAny<int?>(),    // location
                It.IsAny<string>(),  // room
                It.IsAny<DateTimeOffset?>(),  // datetime
                It.IsAny<string>(),  // judge
                It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new SwaggerResponse<ICollection<Lognotes>>(200, new Dictionary<string, IEnumerable<string>>(), darsResults));

        var mockTranscriptsClient = new Mock<DARSCommon.Clients.TranscriptsServices.TranscriptsServicesClient>(MockBehavior.Strict, this.HttpClient);

        var darsService = new DarsService(
            _mockConfig.Object,
            _mockLogger.Object,
            mockLogNotesClient.Object,
            mockTranscriptsClient.Object,
            _mapper);

        return (darsService, mockLogNotesClient, mockTranscriptsClient);
    }

    [Fact]
    public async Task DarsApiSearch_ShouldReturnResults_WithAbsoluteUrls()
    {
        // Arrange
        var date = _faker.Date.Recent();
        var agencyIdentifierCd = _faker.Random.Int(1, 100);
        var courtRoomCd = _faker.Random.AlphaNumeric(5);

        var mockLognotes = new List<Lognotes>
        {
            new() {
                FileName = "logsheet.json",
                Key = _faker.Random.AlphaNumeric(10),
                Url = "path/to/logsheet.json",
                Region = _faker.Address.State(),
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName()
            }
        };

        var setup = SetupDarsService(mockLognotes);

        // Act
        var result = await setup.DarsService.DarsApiSearch(date, agencyIdentifierCd.ToString(), courtRoomCd);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Results);
        Assert.Single(result.Results);
        var firstResult = result.Results.First();
        Assert.Equal("https://logsheet.example.com/path/to/logsheet.json", firstResult.Url);
        Assert.Equal("logsheet.json", firstResult.FileName);
        Assert.Equal(agencyIdentifierCd, firstResult.LocationId);
        Assert.Equal(courtRoomCd, firstResult.CourtRoomCd);

        // Verify that DARS API was called with the agencyIdentifierCd (which is the same as agencyIdentifierCd in our test)
        setup.MockLogNotesClient.Verify(c => c.GetBaseAsync(
            It.IsAny<string>(),
            agencyIdentifierCd,  // This is the agencyIdentifierCd converted to int
            courtRoomCd,
            It.IsAny<DateTimeOffset?>(),
            null,
            It.IsAny<System.Threading.CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task DarsApiSearch_ShouldPreferCcdJsonOverOthers()
    {
        // Arrange
        var date = _faker.Date.Recent();
        var agencyIdentifierCd = _faker.Random.Int(1, 100);
        var courtRoomCd = _faker.Random.AlphaNumeric(5);

        var mockLognotes = new List<Lognotes>
        {
            new() {
                FileName = "logsheet_ccd.html",
                Url = "path/to/logsheet_ccd.html",
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            },
            new() {
                FileName = "logsheet_ccd.json",
                Url = "path/to/logsheet_ccd.json",
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            }
        };

        var setup = SetupDarsService(mockLognotes);

        // Act
        var result = await setup.DarsService.DarsApiSearch(date, agencyIdentifierCd.ToString(), courtRoomCd);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Results);
        Assert.Single(result.Results);
        var firstResult = result.Results.First();
        Assert.Contains("json", firstResult.FileName.ToLowerInvariant());
        Assert.DoesNotContain("html", firstResult.FileName.ToLowerInvariant());
    }

    [Fact]
    public async Task DarsApiSearch_ShouldReturnMultipleFlsLogsheets()
    {
        // Arrange
        var date = _faker.Date.Recent();
        var agencyIdentifierCd = _faker.Random.Int(1, 100);
        var courtRoomCd = _faker.Random.AlphaNumeric(5);

        var mockLognotes = new List<Lognotes>
        {
            new() {
                FileName = "logsheet_fls_1.pdf",
                Url = "path/to/logsheet_fls_1.pdf",
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            },
            new() {
                FileName = "logsheet_fls_2.pdf",
                Url = "path/to/logsheet_fls_2.pdf",
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            }
        };

        var setup = SetupDarsService(mockLognotes);

        // Act
        var result = await setup.DarsService.DarsApiSearch(date, agencyIdentifierCd.ToString(), courtRoomCd);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Results);
        Assert.Equal(2, result.Results.Count());
        Assert.All(result.Results, r => Assert.Contains("fls", r.FileName.ToLowerInvariant()));
    }

    [Fact]
    public async Task DarsApiSearch_ShouldPreferFlsOverHtml()
    {
        // Arrange
        var date = _faker.Date.Recent();
        var agencyIdentifierCd = _faker.Random.Int(1, 100);
        var courtRoomCd = _faker.Random.AlphaNumeric(5);

        var mockLognotes = new List<Lognotes>
        {
            new() {
                FileName = "logsheet_ccd.html",
                Url = "path/to/logsheet_ccd.html",
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            },
            new() {
                FileName = "logsheet_fls.pdf",
                Url = "path/to/logsheet_fls.pdf",
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            }
        };

        var setup = SetupDarsService(mockLognotes);

        // Act
        var result = await setup.DarsService.DarsApiSearch(date, agencyIdentifierCd.ToString(), courtRoomCd);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Results);
        Assert.Single(result.Results);
        var firstResult = result.Results.First();
        Assert.Contains("fls", firstResult.FileName.ToLowerInvariant());
    }

    [Fact]
    public async Task DarsApiSearch_ShouldReturnHtmlWhenNoJsonOrFls()
    {
        // Arrange
        var date = _faker.Date.Recent();
        var agencyIdentifierCd = _faker.Random.Int(1, 100);
        var courtRoomCd = _faker.Random.AlphaNumeric(5);

        var mockLognotes = new List<Lognotes>
        {
            new() {
                FileName = "logsheet_ccd.html",
                Url = "path/to/logsheet_ccd.html",
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            }
        };

        var setup = SetupDarsService(mockLognotes);

        // Act
        var result = await setup.DarsService.DarsApiSearch(date, agencyIdentifierCd.ToString(), courtRoomCd);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Results);
        Assert.Single(result.Results);
        var firstResult = result.Results.First();
        Assert.Contains("html", firstResult.FileName.ToLowerInvariant());
    }

    [Fact]
    public async Task DarsApiSearch_ShouldGroupByCourtRoom()
    {
        // Arrange
        var date = _faker.Date.Recent();
        var agencyIdentifierCd = _faker.Random.Int(1, 100);
        var courtRoomCd1 = "ROOM1";
        var courtRoomCd2 = "ROOM2";

        var mockLognotes = new List<Lognotes>
        {
            new() {
                FileName = "logsheet_room1.json",
                Url = "path/to/logsheet_room1.json",
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd1,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            },
            new() {
                FileName = "logsheet_room2.json",
                Url = "path/to/logsheet_room2.json",
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd2,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            }
        };

        var setup = SetupDarsService(mockLognotes);

        var result = await setup.DarsService.DarsApiSearch(date, agencyIdentifierCd.ToString(), null);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Results);
        Assert.Equal(2, result.Results.Count());
        Assert.Contains(result.Results, r => r.CourtRoomCd == courtRoomCd1);
        Assert.Contains(result.Results, r => r.CourtRoomCd == courtRoomCd2);
    }

    [Fact]
    public async Task DarsApiSearch_ShouldHandleNullUrl()
    {
        // Arrange
        var date = _faker.Date.Recent();
        var agencyIdentifierCd = _faker.Random.Int(1, 100);
        var courtRoomCd = _faker.Random.AlphaNumeric(5);

        var mockLognotes = new List<Lognotes>
        {
            new() {
                FileName = "logsheet.json",
                Url = null,
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            }
        };

        var setup = SetupDarsService(mockLognotes);

        // Act
        var result = await setup.DarsService.DarsApiSearch(date, agencyIdentifierCd.ToString(), courtRoomCd);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Results);
        Assert.Single(result.Results);
        Assert.Null(result.Results.First().Url);
    }

    [Fact]
    public async Task DarsApiSearch_ShouldHandleEmptyResults()
    {
        // Arrange
        var date = _faker.Date.Recent();
        var agencyIdentifierCd = _faker.Random.Int(1, 100);
        var courtRoomCd = _faker.Random.AlphaNumeric(5);

        var mockLognotes = new List<Lognotes>();

        var setup = SetupDarsService(mockLognotes);

        // Act
        var result = await setup.DarsService.DarsApiSearch(date, agencyIdentifierCd.ToString(), courtRoomCd);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Results);
        Assert.Empty(result.Results);
    }

    [Fact]
    public async Task DarsApiSearch_ShouldTrimSlashesInUrl()
    {
        // Arrange
        var date = _faker.Date.Recent();
        var agencyIdentifierCd = _faker.Random.Int(1, 100);
        var courtRoomCd = _faker.Random.AlphaNumeric(5);

        var mockLognotes = new List<Lognotes>
        {
            new() {
                FileName = "logsheet.json",
                Url = "/path/to/logsheet.json",
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            }
        };

        var setup = SetupDarsService(mockLognotes);

        // Act
        var result = await setup.DarsService.DarsApiSearch(date, agencyIdentifierCd.ToString(), courtRoomCd);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Results);
        Assert.Single(result.Results);
        var firstResult = result.Results.First();
        Assert.Equal("https://logsheet.example.com/path/to/logsheet.json", firstResult.Url);
        Assert.DoesNotContain("//path", firstResult.Url);
    }

    [Fact]
    public async Task DarsApiSearch_ShouldHandleNullFileName()
    {
        // Arrange
        var date = _faker.Date.Recent();
        var agencyIdentifierCd = _faker.Random.Int(1, 100);
        var courtRoomCd = _faker.Random.AlphaNumeric(5);

        var mockLognotes = new List<Lognotes>
        {
            new() {
                FileName = null,
                Url = "path/to/logsheet",
                Location = agencyIdentifierCd,
                LocationName = _faker.Address.City(),
                Room = courtRoomCd,
                DateTime = date.ToString("yyyy-MM-dd"),
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            }
        };

        var setup = SetupDarsService(mockLognotes);

        // Act
        var result = await setup.DarsService.DarsApiSearch(date, agencyIdentifierCd.ToString(), courtRoomCd);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Results);
        Assert.Single(result.Results);
        Assert.Null(result.Results.First().FileName);
    }

    [Fact]
    public async Task DarsApiSearch_ShouldMapAllFields()
    {
        // Arrange
        var date = _faker.Date.Recent();
        var agencyIdentifierCd = _faker.Random.Int(1, 100);
        var courtRoomCd = _faker.Random.AlphaNumeric(5);
        var expectedDateTime = date.ToString("yyyy-MM-dd");
        var expectedLocationName = _faker.Address.City();

        var mockLognotes = new List<Lognotes>
        {
            new() {
                FileName = "logsheet.json",
                Url = "path/to/logsheet.json",
                Location = agencyIdentifierCd,
                LocationName = expectedLocationName,
                Room = courtRoomCd,
                DateTime = expectedDateTime,
                Judge = _faker.Name.FullName(),
                Key = _faker.Random.AlphaNumeric(10),
                Region = _faker.Address.State()
            }
        };

        var setup = SetupDarsService(mockLognotes);

        // Act
        var result = await setup.DarsService.DarsApiSearch(date, agencyIdentifierCd.ToString(), courtRoomCd);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Results);
        Assert.Single(result.Results);
        var firstResult = result.Results.First();
        Assert.Equal(expectedDateTime, firstResult.Date);
        Assert.Equal(agencyIdentifierCd, firstResult.LocationId);
        Assert.Equal(courtRoomCd, firstResult.CourtRoomCd);
        Assert.Equal("logsheet.json", firstResult.FileName);
        Assert.Contains("https://logsheet.example.com/path/to/logsheet.json", firstResult.Url);
        Assert.Equal(expectedLocationName, firstResult.LocationNm);
    }
    #region GetCompletedDocuments Tests

    private static void SetupCompletedOrder(
        Mock<Transcripts.TranscriptsServicesClient> client,
        int orderId,
        Transcripts.Files[] files,
        params Transcripts.Documents[] documents)
    {
        client.Setup(c => c.GetByOrderIdBaseAsync(orderId.ToString(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Transcripts.SwaggerResponse<Transcripts.TranscriptsOrdersOrderIdGetOKResponseContent>(
                200, new Dictionary<string, IEnumerable<string>>(), new() { Id = orderId, Files = files, Documents = documents }));
    }

    private static void SetupCivilOrderMetadata(Mock<Transcripts.TranscriptsServicesClient> client,
        IEnumerable<Transcripts.Documents> documents, string physicalFileId)
    {
        foreach (var group in documents.GroupBy(doc => doc.OrderId.Value))
        {
            SetupCompletedOrder(client, group.Key,
                [new Transcripts.Files { Id = group.Key + 1000, PhysicalFileId = physicalFileId, CourtLevelCd = "P" }],
                group.Select(doc => new Transcripts.Documents
                {
                    Id = doc.Id,
                    OrderId = doc.OrderId,
                    Appearances = [new Transcripts.Appearances { FileId = group.Key + 1000 }]
                }).ToArray());
        }
    }

    [Fact]
    public async Task GetCompletedDocuments_ShouldReturnDocuments_WhenFound()
    {
        // Arrange
        var physicalFileId = _faker.Random.AlphaNumeric(10);
        var expectedDocuments = new List<DARSCommon.Clients.TranscriptsServices.Documents>
        {
            new() {
                Id = _faker.Random.Int(1, 1000),
                OrderId = _faker.Random.Int(1, 1000),
                Description = _faker.Lorem.Sentence(),
                FileName = _faker.System.FileName("pdf"),
                PagesComplete = _faker.Random.Int(1, 100),
                StatusCodeId = 1
            },
            new() {
                Id = _faker.Random.Int(1, 1000),
                OrderId = _faker.Random.Int(1, 1000),
                Description = _faker.Lorem.Sentence(),
                FileName = _faker.System.FileName("pdf"),
                PagesComplete = _faker.Random.Int(1, 100),
                StatusCodeId = 1
            }
        };

        var setup = SetupDarsService([]);
        SetupCivilOrderMetadata(setup.MockTranscriptsClient, expectedDocuments, physicalFileId);

        setup.MockTranscriptsClient
            .Setup(c => c.GetCompletedDocumentsBaseAsync(
                It.IsAny<string>(),  // mdocJustinNo
                It.IsAny<string>(),  // physicalFileId
                It.IsAny<bool?>(),   // returnchildrecords
                It.IsAny<string>(),  // sortbyfield
                It.IsAny<int?>(),    // pagenumber
                It.IsAny<int?>(),    // pagesize
                It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new DARSCommon.Clients.TranscriptsServices.SwaggerResponse<System.Collections.Generic.ICollection<DARSCommon.Clients.TranscriptsServices.Documents>>(
                200,
                new Dictionary<string, IEnumerable<string>>(),
                expectedDocuments));

        // Act
        var result = await setup.DarsService.GetCompletedDocuments(physicalFileId, null, true);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(2, result.Count());
        Assert.Equal(expectedDocuments.Select(document => document.Id.Value), result.Select(document => document.Id));
        setup.MockTranscriptsClient.Verify(c => c.GetCompletedDocumentsBaseAsync(
            null,
            physicalFileId,
            true,
            It.IsAny<string>(),
            It.IsAny<int?>(),
            It.IsAny<int?>(),
            It.IsAny<System.Threading.CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetCompletedDocuments_ShouldReturnEmptyList_WhenNoDocumentsFound()
    {
        // Arrange
        var physicalFileId = _faker.Random.AlphaNumeric(10);

        var setup = SetupDarsService([]);

        setup.MockTranscriptsClient
            .Setup(c => c.GetCompletedDocumentsBaseAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool?>(),
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<int?>(),
                It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new DARSCommon.Clients.TranscriptsServices.SwaggerResponse<System.Collections.Generic.ICollection<DARSCommon.Clients.TranscriptsServices.Documents>>(
                200,
                new Dictionary<string, IEnumerable<string>>(),
                []));

        // Act
        var result = await setup.DarsService.GetCompletedDocuments(physicalFileId, null, true);

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetCompletedDocuments_ShouldPassCorrectParameters_WithPhysicalFileId()
    {
        // Arrange
        var physicalFileId = "12345";
        var returnChildRecords = true;

        var setup = SetupDarsService([]);

        setup.MockTranscriptsClient
            .Setup(c => c.GetCompletedDocumentsBaseAsync(
                null,
                physicalFileId,
                returnChildRecords,
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<int?>(),
                It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new DARSCommon.Clients.TranscriptsServices.SwaggerResponse<System.Collections.Generic.ICollection<DARSCommon.Clients.TranscriptsServices.Documents>>(
                200,
                new Dictionary<string, IEnumerable<string>>(),
                []));

        // Act
        await setup.DarsService.GetCompletedDocuments(physicalFileId, null, returnChildRecords);

        // Assert
        setup.MockTranscriptsClient.Verify(c => c.GetCompletedDocumentsBaseAsync(
            null,
            physicalFileId,
            returnChildRecords,
            It.IsAny<string>(),
            It.IsAny<int?>(),
            It.IsAny<int?>(),
            It.IsAny<System.Threading.CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetCompletedDocuments_ShouldPassCorrectParameters_WithMdocJustinNo()
    {
        // Arrange
        var mdocJustinNo = "54321";
        var returnChildRecords = false;

        var setup = SetupDarsService([]);

        setup.MockTranscriptsClient
            .Setup(c => c.GetCompletedDocumentsBaseAsync(
                mdocJustinNo,
                null,
                returnChildRecords,
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<int?>(),
                It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new DARSCommon.Clients.TranscriptsServices.SwaggerResponse<System.Collections.Generic.ICollection<DARSCommon.Clients.TranscriptsServices.Documents>>(
                200,
                new Dictionary<string, IEnumerable<string>>(),
                []));

        // Act
        await setup.DarsService.GetCompletedDocuments(null, mdocJustinNo, returnChildRecords);

        // Assert
        setup.MockTranscriptsClient.Verify(c => c.GetCompletedDocumentsBaseAsync(
            mdocJustinNo,
            null,
            returnChildRecords,
            It.IsAny<string>(),
            It.IsAny<int?>(),
            It.IsAny<int?>(),
            It.IsAny<System.Threading.CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetCompletedDocuments_ShouldPassCorrectParameters_WithBothIds()
    {
        // Arrange
        var physicalFileId = "12345";
        var mdocJustinNo = "54321";
        var returnChildRecords = true;

        var setup = SetupDarsService([]);

        setup.MockTranscriptsClient
            .Setup(c => c.GetCompletedDocumentsBaseAsync(
                mdocJustinNo,
                physicalFileId,
                returnChildRecords,
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<int?>(),
                It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new DARSCommon.Clients.TranscriptsServices.SwaggerResponse<System.Collections.Generic.ICollection<DARSCommon.Clients.TranscriptsServices.Documents>>(
                200,
                new Dictionary<string, IEnumerable<string>>(),
                []));

        // Act
        await setup.DarsService.GetCompletedDocuments(physicalFileId, mdocJustinNo, returnChildRecords);

        // Assert
        setup.MockTranscriptsClient.Verify(c => c.GetCompletedDocumentsBaseAsync(
            mdocJustinNo,
            physicalFileId,
            returnChildRecords,
            It.IsAny<string>(),
            It.IsAny<int?>(),
            It.IsAny<int?>(),
            It.IsAny<System.Threading.CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetCompletedDocuments_ShouldReturnAllDocumentFields()
    {
        // Arrange
        var physicalFileId = _faker.Random.AlphaNumeric(10);
        var expectedId = _faker.Random.Int(1, 1000);
        var expectedOrderId = _faker.Random.Int(1, 1000);
        var expectedDescription = _faker.Lorem.Sentence();
        var expectedFileName = _faker.System.FileName("pdf");
        var expectedPages = _faker.Random.Int(1, 100);

        var expectedDocuments = new List<DARSCommon.Clients.TranscriptsServices.Documents>
        {
            new() {
                Id = expectedId,
                OrderId = expectedOrderId,
                Description = expectedDescription,
                FileName = expectedFileName,
                PagesComplete = expectedPages,
                StatusCodeId = 1
            }
        };

        var setup = SetupDarsService([]);
        SetupCivilOrderMetadata(setup.MockTranscriptsClient, expectedDocuments, physicalFileId);

        setup.MockTranscriptsClient
            .Setup(c => c.GetCompletedDocumentsBaseAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool?>(),
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<int?>(),
                It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new DARSCommon.Clients.TranscriptsServices.SwaggerResponse<System.Collections.Generic.ICollection<DARSCommon.Clients.TranscriptsServices.Documents>>(
                200,
                new Dictionary<string, IEnumerable<string>>(),
                expectedDocuments));

        // Act
        var result = await setup.DarsService.GetCompletedDocuments(physicalFileId, null, true);

        // Assert
        Assert.NotNull(result);
        Assert.Single(result);
        var document = result.First();
        Assert.Equal(expectedId, document.Id);
        Assert.Equal(expectedOrderId, document.OrderId);
        Assert.Equal(expectedDescription, document.Description);
        Assert.Equal(expectedFileName, document.FileName);
        Assert.Equal(expectedPages, document.PagesComplete);
    }

    [Fact]
    public async Task GetCompletedDocuments_ShouldHandleNullResult()
    {
        // Arrange
        var physicalFileId = _faker.Random.AlphaNumeric(10);

        var setup = SetupDarsService([]);

        setup.MockTranscriptsClient
            .Setup(c => c.GetCompletedDocumentsBaseAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool?>(),
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<int?>(),
                It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new DARSCommon.Clients.TranscriptsServices.SwaggerResponse<System.Collections.Generic.ICollection<DARSCommon.Clients.TranscriptsServices.Documents>>(
                200,
                new Dictionary<string, IEnumerable<string>>(),
                null));

        // Act
        var result = await setup.DarsService.GetCompletedDocuments(physicalFileId, null, true);

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result);
    }
    [Theory]
    [InlineData("P", false)]
    [InlineData(null, false)]
    [InlineData("S", true)]
    [InlineData("A", true)]
    public async Task GetCompletedDocuments_ChecksAllRelatedFilesEvenWithoutRequestedChildRecords(string associatedLevel, bool excluded)
    {
        var setup = SetupDarsService([]);
        var document = new Transcripts.Documents { Id = 456, OrderId = 123 };
        setup.MockTranscriptsClient.Setup(c => c.GetCompletedDocumentsBaseAsync("100", null, false, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Transcripts.SwaggerResponse<ICollection<Transcripts.Documents>>(200, new Dictionary<string, IEnumerable<string>>(), [document]));
        SetupCompletedOrder(setup.MockTranscriptsClient, 123,
            [new Transcripts.Files { Id = 1, MDocJustinNo = "100", CourtLevelCd = "P" },
                new Transcripts.Files { Id = 2, PhysicalFileId = "200", CourtLevelCd = associatedLevel }],
            new Transcripts.Documents
            {
                Id = 456,
                OrderId = 123,
                Appearances = [new Transcripts.Appearances { FileId = 1 }, new Transcripts.Appearances { FileId = 2 }]
            });

        var listing = await setup.DarsService.GetCompletedDocuments(null, "100", false);
        if (excluded)
        {
            Assert.Empty(listing);
        }
        else
        {
            var result = Assert.Single(listing);
            Assert.Equal(456, result.Id);
            Assert.True(result.Appearances?.Any() != true);
        }
    }

    [Fact]
    public async Task GetCompletedDocuments_ChecksAssociationsInTheRawListingBeforeMapping()
    {
        var setup = SetupDarsService([]);
        var restrictedAppearance = new Transcripts.Appearances { Id = 21, FileId = 2 };
        var document = new Transcripts.Documents { Id = 456, OrderId = 123, Appearances = [restrictedAppearance] };
        setup.MockTranscriptsClient.Setup(c => c.GetCompletedDocumentsBaseAsync(null, "100", true, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Transcripts.SwaggerResponse<ICollection<Transcripts.Documents>>(200, new Dictionary<string, IEnumerable<string>>(), [document]));
        SetupCompletedOrder(setup.MockTranscriptsClient, 123,
            [new Transcripts.Files { Id = 1, PhysicalFileId = "100", CourtLevelCd = "P" },
                new Transcripts.Files { Id = 2, MDocJustinNo = "200", CourtLevelCd = "A" }],
            new Transcripts.Documents { Id = 456, OrderId = 123, Appearances = [new Transcripts.Appearances { Id = 11, FileId = 1 }] });

        Assert.Empty(await setup.DarsService.GetCompletedDocuments("100", null, true));
    }

    [Fact]
    public async Task GetCompletedDocuments_FiltersProhibitedAndUnresolvedTranscriptsInOriginalOrder()
    {
        var setup = SetupDarsService([]);
        var first = new Transcripts.Documents
        {
            Id = 459,
            OrderId = 123,
            Description = "First",
            PagesComplete = 12,
            Appearances = [new Transcripts.Appearances { Id = 11, FileId = 1 }]
        };
        var supreme = new Transcripts.Documents { Id = 456, OrderId = 123, Appearances = [new Transcripts.Appearances { FileId = 2 }] };
        var second = new Transcripts.Documents
        {
            Id = 458,
            OrderId = 124,
            FileName = "second.pdf",
            Appearances = [new Transcripts.Appearances { FileId = 1 }]
        };
        var appeal = new Transcripts.Documents { Id = 457, OrderId = 123, Appearances = [new Transcripts.Appearances { FileId = 3 }] };
        var unresolved = new Transcripts.Documents { Id = 460, OrderId = 123, Appearances = [new Transcripts.Appearances { FileId = 99 }] };
        var third = new Transcripts.Documents { Id = 455, OrderId = 123, Appearances = [new Transcripts.Appearances { FileId = 1 }] };
        setup.MockTranscriptsClient.Setup(c => c.GetCompletedDocumentsBaseAsync(null, "100", true, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Transcripts.SwaggerResponse<ICollection<Transcripts.Documents>>(200, new Dictionary<string, IEnumerable<string>>(),
                [first, supreme, second, appeal, unresolved, third]));
        SetupCompletedOrder(setup.MockTranscriptsClient, 123,
            [new Transcripts.Files { Id = 1, PhysicalFileId = "100", CourtLevelCd = "P" },
                new Transcripts.Files { Id = 2, PhysicalFileId = "200", CourtLevelCd = "S" },
                new Transcripts.Files { Id = 3, MDocJustinNo = "300", CourtLevelCd = "A" }]);
        SetupCompletedOrder(setup.MockTranscriptsClient, 124, [new Transcripts.Files { Id = 1, PhysicalFileId = "100" }]);

        var listing = (await setup.DarsService.GetCompletedDocuments("100", null, true)).ToList();

        Assert.Equal(new[] { 459, 458, 455 }, listing.Select(document => document.Id));
        Assert.Equal("First", listing[0].Description);
        Assert.Equal(12, listing[0].PagesComplete);
        Assert.Equal(11, Assert.Single(listing[0].Appearances).Id);
        Assert.Equal("second.pdf", listing[1].FileName);
        setup.MockTranscriptsClient.Verify(c => c.GetByOrderIdBaseAsync(It.IsAny<string>(), true, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Theory]
    [InlineData(404)]
    [InlineData(401)]
    [InlineData(503)]
    public async Task GetCompletedDocuments_OnlyFiltersMissingAppearanceMetadata(int status)
    {
        var setup = SetupDarsService([]);
        var unresolved = new Transcripts.Documents { Id = 456, OrderId = 123 };
        var allowed = new Transcripts.Documents { Id = 457, OrderId = 123, Appearances = [new Transcripts.Appearances { FileId = 1 }] };
        setup.MockTranscriptsClient.Setup(c => c.GetCompletedDocumentsBaseAsync(null, "100", true, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Transcripts.SwaggerResponse<ICollection<Transcripts.Documents>>(200, new Dictionary<string, IEnumerable<string>>(),
                [unresolved, allowed]));
        SetupCompletedOrder(setup.MockTranscriptsClient, 123, [new Transcripts.Files { Id = 1, PhysicalFileId = "100", CourtLevelCd = "P" }]);
        var failure = new Transcripts.ApiException("Appearance lookup failed", status, string.Empty, new Dictionary<string, IEnumerable<string>>(), null);
        setup.MockTranscriptsClient.Setup(c => c.GetAppearancesBaseAsync("123", "456", null, null, null, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure);

        if (status == 404)
            Assert.Equal(457, Assert.Single(await setup.DarsService.GetCompletedDocuments("100", null, true)).Id);
        else
            Assert.Same(failure, await Assert.ThrowsAsync<Transcripts.ApiException>(() => setup.DarsService.GetCompletedDocuments("100", null, true)));
    }

    [Fact]
    public async Task GetTranscripts_ProhibitedRequestedParentReturnsForbiddenEvenWhenAllTranscriptsAreUnresolved()
    {
        var setup = SetupDarsService([]);
        var document = new Transcripts.Documents { Id = 456, OrderId = 123, Appearances = [new Transcripts.Appearances { FileId = 99 }] };
        setup.MockTranscriptsClient.Setup(c => c.GetCompletedDocumentsBaseAsync(null, "100", true, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Transcripts.SwaggerResponse<ICollection<Transcripts.Documents>>(200, new Dictionary<string, IEnumerable<string>>(), [document]));
        SetupCompletedOrder(setup.MockTranscriptsClient, 123,
            [new Transcripts.Files { Id = 1, PhysicalFileId = "100", CourtLevelCd = "S" }]);

        var controller = new DarsController(setup.DarsService, Mock.Of<ILogger<DarsController>>(), new TranscriptSearchRequestValidator(), null);
        var middleware = new ErrorHandlingMiddleware(async _ =>
        {
            await controller.GetTranscripts(new TranscriptSearchRequest { PhysicalFileId = "100", ReturnChildRecords = true });
        }, Mock.Of<IWebHostEnvironment>(), Mock.Of<ILogger<ErrorHandlingMiddleware>>(), Options.Create(new JsonOptions()));
        using var body = new MemoryStream();
        var context = new DefaultHttpContext { Response = { Body = body } };

        await middleware.Invoke(context, null);

        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("100", null)]
    [InlineData(null, "200")]
    public async Task GetCompletedDocuments_UsesDarsMetadataWhenRequestedParentIsOmitted(string physicalFileId, string mdocJustinNo)
    {
        var setup = SetupDarsService([]);
        var document = new Transcripts.Documents
        {
            Id = 456,
            OrderId = 123,
            Appearances = [new Transcripts.Appearances { FileId = 1 }]
        };
        setup.MockTranscriptsClient.Setup(c => c.GetCompletedDocumentsBaseAsync(mdocJustinNo, physicalFileId, true, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Transcripts.SwaggerResponse<ICollection<Transcripts.Documents>>(200, new Dictionary<string, IEnumerable<string>>(), [document]));
        SetupCompletedOrder(setup.MockTranscriptsClient, 123, [new Transcripts.Files { Id = 1 }], document);

        var listing = await setup.DarsService.GetCompletedDocuments(physicalFileId, mdocJustinNo, true);

        Assert.Equal(456, Assert.Single(listing).Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("A")]
    public async Task GetAuthorizedBinderTranscriptIds_UsesExplicitParentClassificationWhenSupplied(string parentCourtLevel)
    {
        var setup = SetupDarsService([]);
        var document = new Transcripts.Documents
        {
            Id = 456,
            OrderId = 123,
            Appearances = [new Transcripts.Appearances { FileId = 2 }]
        };
        setup.MockTranscriptsClient.Setup(c => c.GetCompletedDocumentsBaseAsync(null, "100", true, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Transcripts.SwaggerResponse<ICollection<Transcripts.Documents>>(
                200, new Dictionary<string, IEnumerable<string>>(), [document]));
        Transcripts.Files[] files = parentCourtLevel == null
            ? [new Transcripts.Files { Id = 2, PhysicalFileId = "200", CourtLevelCd = "P" }]
            : [new Transcripts.Files { Id = 1, PhysicalFileId = "100", CourtLevelCd = parentCourtLevel },
                new Transcripts.Files { Id = 2, PhysicalFileId = "200", CourtLevelCd = "P" }];
        SetupCompletedOrder(setup.MockTranscriptsClient, 123, files, document);
        var selected = new HashSet<(int, int)> { (123, 456) };

        if (parentCourtLevel == null)
            Assert.Equal((123, 456), Assert.Single(await setup.DarsService.GetAuthorizedBinderTranscriptIds("100", selected)));
        else
            await Assert.ThrowsAsync<CourtFileDeniedException>(() => setup.DarsService.GetAuthorizedBinderTranscriptIds("100", selected));
    }

    #endregion
}
