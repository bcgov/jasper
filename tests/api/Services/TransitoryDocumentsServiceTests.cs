using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Bogus;
using LazyCache;
using LazyCache.Providers;
using Mapster;
using MapsterMapper;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Scv.Api.Infrastructure.Authentication;
using Scv.Api.Infrastructure.Mappings;
using Scv.Api.Infrastructure.Options;
using Scv.Api.Services;
using Scv.Core.Exceptions;
using TDCommon.Clients.DocumentsServices;
using Xunit;
using JCRegion = JCCommon.Clients.LocationServices.Region;

namespace tests.api.Services;

public class TransitoryDocumentsServiceTests : ServiceTestBase
{
    private const string SearchLocationId = "123";
    private const string ValidationErrorJson = """{"errors":{"path":["Upstream validation detail"]}}""";
    private const string LegacyErrorDetail = "Rejected by P-drive";
    private const string LegacyErrorJson = "\"" + LegacyErrorDetail + "\"";
    private readonly Mock<ILogger<TransitoryDocumentsService>> _mockLogger;
    private readonly Mock<IConfiguration> _mockConfig;
    private readonly Faker _faker;
    private readonly IMapper _mapper;
    private static readonly string[] value = ["application/pdf"];
    private static readonly string[] valueArray = ["text/plain; charset=utf-8"];
    private static readonly string[] valueArray0 = ["attachment; filename=\"file.docx\""];

    public TransitoryDocumentsServiceTests()
    {
        _faker = new Faker();
        _mockLogger = new Mock<ILogger<TransitoryDocumentsService>>();
        _mockConfig = new Mock<IConfiguration>();

        var mockCachingSection = new Mock<IConfigurationSection>();
        mockCachingSection.Setup(s => s.Value).Returns("60");
        _mockConfig.Setup(c => c.GetSection("Caching:LocationExpiryMinutes")).Returns(mockCachingSection.Object);
        _mockConfig.Setup(c => c.GetSection("Caching:FileExpiryMinutes")).Returns(mockCachingSection.Object);
        _mockConfig.Setup(c => c.GetSection("Caching:TdSearchExpiryMinutes")).Returns(mockCachingSection.Object);

        var config = new TypeAdapterConfig();
        config.Apply(new TransitoryDocumentsMapping());
        config.Apply(new LocationMapping());
        _mapper = new Mapper(config);
    }

    private (TransitoryDocumentsService service,
        Mock<ITransitoryDocumentsClientService> mockTdClient,
        Mock<ILocationService> mockLocationService,
        Mock<IKeycloakTokenService> mockKeycloakTokenService) SetupService(
            List<TDCommon.Clients.DocumentsServices.FileMetadataDto> searchResults = null,
            Scv.Models.Location.Location location = null,
            JCRegion region = null,
            ITransitoryDocumentsClientService tdClient = null)
    {
        var mockTdClient = new Mock<ITransitoryDocumentsClientService>();
        var mockKeycloakTokenService = new Mock<IKeycloakTokenService>();
        var mockLocationService = new Mock<ILocationService>();
        var keycloakOptions = Options.Create(new TdKeycloakClientOptions
        {
            Authority = "https://keycloak",
            Audience = "jasper",
            ClientId = "client-id",
            ServiceAccountSecret = "secret"
        });

        var bearerToken = _faker.Random.AlphaNumeric(50);
        mockKeycloakTokenService
            .Setup(k => k.GetServiceAccountTokenAsync(It.IsAny<KeycloakClientOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(bearerToken);

        // SetBearerToken can now be mocked since it's part of the interface
        mockTdClient.Setup(c => c.SetBearerToken(It.IsAny<string>()));

        if (searchResults != null)
        {
            mockTdClient
                .Setup(c => c.SearchAsync(
                    It.IsAny<TransitoryDocumentSearchRequest>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(searchResults);
        }

        if (location != null)
        {
            mockLocationService
                .Setup(l => l.GetLocations(It.IsAny<bool>()))
                .ReturnsAsync([location]);
        }

        if (region != null)
        {
            mockLocationService
                .Setup(l => l.GetRegion(It.IsAny<string>()))
                .ReturnsAsync(region);
        }

        var service = new TransitoryDocumentsService(
            _mockLogger.Object,
            tdClient ?? mockTdClient.Object,
            mockLocationService.Object,
            mockKeycloakTokenService.Object,
            keycloakOptions,
            _mockConfig.Object,
            _mapper,
            new CachingService(new Lazy<ICacheProvider>(() =>
                new MemoryCacheProvider(new MemoryCache(new MemoryCacheOptions())))));

        return (service, mockTdClient, mockLocationService, mockKeycloakTokenService);
    }

    private (TransitoryDocumentsService service, Mock<ITransitoryDocumentsClientService> mockTdClient)
        SetupSearchService(ITransitoryDocumentsClientService tdClient = null)
    {
        var location = Scv.Models.Location.Location.Create("Test court", SearchLocationId, SearchLocationId, true, []);
        location.ShortName = "Test";
        location.AgencyIdentifierCd = "TST";
        var region = new JCRegion { RegionId = 1, RegionName = "Test region" };

        var (service, mockTdClient, _, _) = SetupService(location: location, region: region, tdClient: tdClient);
        return (service, mockTdClient);
    }

    private TransitoryDocumentsClientService SetupHttpError(HttpStatusCode statusCode, string json)
    {
        SetupMockResponse(statusCode, JToken.Parse(json));
        return new TransitoryDocumentsClientService(new TransitoryDocumentsClient(HttpClient));
    }

    private void VerifyErrorLog(string message, Exception exception = null)
    {
        _mockLogger.Verify(logger => logger.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => state.ToString() == message),
            exception,
            It.IsAny<Func<It.IsAnyType, Exception, string>>()), Times.Once);
    }

    #region ListSharedDocuments Tests

    [Fact]
    public async Task ListSharedDocuments_ShouldReturnMappedResults_WhenSearchSucceeds()
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");

        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = _faker.Random.AlphaNumeric(5);
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);

        var region = new JCRegion
        {
            RegionId = _faker.Random.Int(1, 10),
            RegionName = _faker.Address.State(),
            RegionLocations = []
        };

        var tdResults = new List<TDCommon.Clients.DocumentsServices.FileMetadataDto>
        {
            new() {
                FileName = "test.pdf",
                Extension = ".pdf",
                SizeBytes = 1024,
                CreatedUtc = DateTimeOffset.UtcNow,
                RelativePath = "path/to/test.pdf",
                MatchedRoomFolder = roomCode
            }
        };

        var (service, mockTdClient, _, _) = SetupService(tdResults, location, region);

        // Act
        var result = await service.ListSharedDocuments(locationId, roomCode, date);

        // Assert
        Assert.NotNull(result);
        Assert.False(result.IsCached);
        Assert.NotEqual(default, result.RetrievedAtUtc);
        var resultList = result.Documents;
        Assert.Single(resultList);
        Assert.Equal("test.pdf", resultList[0].FileName);
        Assert.Equal(".pdf", resultList[0].Extension);
        Assert.Equal(1024, resultList[0].SizeBytes);
        Assert.Equal("path/to/test.pdf", resultList[0].RelativePath);
        Assert.Equal(roomCode, resultList[0].MatchedRoomFolder);

        mockTdClient.Verify(c => c.SearchAsync(
            It.Is<TransitoryDocumentSearchRequest>(r =>
                r.RoomCd == roomCode &&
                r.AgencyIdentifierCd == location.AgencyIdentifierCd &&
                r.LocationShortName == location.ShortName &&
                r.RegionCode == region.RegionId.ToString() &&
                r.RegionName == region.RegionName),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "")]
    [InlineData(true, @"CTR001\Filings\Issued Orders")]
    public async Task ListSharedDocuments_ShouldPreserveDirectoryMetadata_FromPDriveResponseAndCache(
        bool includeRelativeDirectory, string relativeDirectory)
    {
        // Arrange
        const string roomCode = "CTR001";
        const string date = "2025-10-31";
        var matchedRoomFolder = relativeDirectory == string.Empty ? null : roomCode;
        var relativePath = matchedRoomFolder == null
            ? $@"Test region\Test court\{date}\test.pdf"
            : $@"Test region\Test court\{date}\{roomCode}\Filings\Issued Orders\test.pdf";
        var documentJson = new JObject
        {
            ["fileName"] = "test.pdf",
            ["extension"] = ".pdf",
            ["sizeBytes"] = 1024,
            ["createdUtc"] = "2025-10-31T17:30:00Z",
            ["relativePath"] = relativePath,
            ["matchedRoomFolder"] = new JValue(matchedRoomFolder)
        };
        if (includeRelativeDirectory)
        {
            documentJson["relativeDirectory"] = new JValue(relativeDirectory);
        }

        SetupMockResponse(HttpStatusCode.OK, new JArray(documentJson));
        var client = new TransitoryDocumentsClientService(new TransitoryDocumentsClient(HttpClient));
        var (service, _) = SetupSearchService(client);

        // Act
        var firstResult = await service.ListSharedDocuments(SearchLocationId, roomCode, date);
        var cachedResult = await service.ListSharedDocuments(SearchLocationId, roomCode, date);

        // Assert
        Assert.False(firstResult.IsCached);
        Assert.True(cachedResult.IsCached);
        Assert.Equal(firstResult.RetrievedAtUtc, cachedResult.RetrievedAtUtc);
        foreach (var result in new[] { firstResult, cachedResult })
        {
            var document = Assert.Single(result.Documents);
            Assert.Equal(relativeDirectory, document.RelativeDirectory);
            Assert.Equal(relativePath, document.RelativePath);
            Assert.Equal(matchedRoomFolder, document.MatchedRoomFolder);
        }

        VerifyHttpRequest(HttpMethod.Post, "api/documents/search");
        MockHandler.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldMapDateTimeOffsetToDateTime_Correctly()
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");

        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = _faker.Random.AlphaNumeric(5);
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);

        var region = new JCRegion
        {
            RegionId = _faker.Random.Int(1, 10),
            RegionName = _faker.Address.State(),
            RegionLocations = []
        };

        var expectedDateTime = new DateTimeOffset(2024, 1, 15, 10, 30, 0, TimeSpan.Zero);
        var tdResults = new List<FileMetadataDto>
        {
            new() {
                FileName = "test.pdf",
                Extension = ".pdf",
                SizeBytes = 1024,
                CreatedUtc = expectedDateTime,
                RelativePath = "path/to/test.pdf",
                MatchedRoomFolder = null
            }
        };

        var (service, _, _, _) = SetupService(tdResults, location, region);

        // Act
        var result = await service.ListSharedDocuments(locationId, roomCode, date);

        // Assert
        var resultList = result.Documents;
        Assert.Single(resultList);
        Assert.Equal(expectedDateTime.UtcDateTime, resultList[0].CreatedUtc);
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldReturnEmptyList_WhenNoResultsFound()
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");

        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = _faker.Random.AlphaNumeric(5);
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);

        var region = new JCRegion
        {
            RegionId = _faker.Random.Int(1, 10),
            RegionName = _faker.Address.State(),
            RegionLocations = []
        };

        var tdResults = new List<TDCommon.Clients.DocumentsServices.FileMetadataDto>();

        var (service, _, _, _) = SetupService(tdResults, location, region);

        // Act
        var result = await service.ListSharedDocuments(locationId, roomCode, date);

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result.Documents);
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldCacheEmptyResults()
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");
        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = _faker.Random.AlphaNumeric(5);
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);
        var region = new JCRegion
        {
            RegionId = _faker.Random.Int(1, 10),
            RegionName = _faker.Address.State(),
            RegionLocations = []
        };
        var (service, mockTdClient, _, _) = SetupService([], location, region);

        // Act
        var firstResult = await service.ListSharedDocuments(locationId, roomCode, date);
        var secondResult = await service.ListSharedDocuments(locationId, roomCode, date);

        // Assert
        Assert.Empty(firstResult.Documents);
        Assert.Empty(secondResult.Documents);
        Assert.False(firstResult.IsCached);
        Assert.True(secondResult.IsCached);
        Assert.Equal(firstResult.RetrievedAtUtc, secondResult.RetrievedAtUtc);
        mockTdClient.Verify(
            client => client.SearchAsync(
                It.IsAny<TransitoryDocumentSearchRequest>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldLogAndWrapLegacyStringException()
    {
        // Arrange
        var (service, mockTdClient) = SetupSearchService();
        var upstreamException = new ApiException<string>(
            "Bad Request", 400, LegacyErrorJson, new Dictionary<string, IEnumerable<string>>(), LegacyErrorDetail, null);
        mockTdClient
            .Setup(client => client.SearchAsync(It.IsAny<TransitoryDocumentSearchRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(upstreamException);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<ApiException>(() =>
            service.ListSharedDocuments(SearchLocationId, "101", "2025-10-31"));
        Assert.Equal(upstreamException.StatusCode, exception.StatusCode);
        Assert.Equal(upstreamException.Response, exception.Response);
        Assert.Same(upstreamException.Headers, exception.Headers);
        Assert.Same(upstreamException, exception.InnerException);
        VerifyErrorLog(
            $"API Exception when calling Transitory Documents API: {upstreamException.Message}, result: {LegacyErrorDetail}",
            upstreamException);
    }

    [Theory]
    [InlineData(ValidationErrorJson, typeof(ApiException<ValidationProblemDetails>), false)]
    [InlineData(LegacyErrorJson, typeof(ApiException), true)]
    [InlineData("null", typeof(ApiException), false)]
    public async Task ListSharedDocuments_ShouldLogAndPropagateGeneratedBadRequest(
        string json, Type exceptionType, bool deserializationFailed)
    {
        // Arrange
        var client = SetupHttpError(HttpStatusCode.BadRequest, json);
        var (service, _) = SetupSearchService(client);

        // Act & Assert
        var exception = (ApiException)await Assert.ThrowsAsync(exceptionType, () =>
            service.ListSharedDocuments(SearchLocationId, "101", "2025-10-31"));
        Assert.Equal(400, exception.StatusCode);
        Assert.Equal(deserializationFailed, exception.InnerException is JsonException);
        VerifyErrorLog("API Exception when calling Transitory Documents API. Status: 400");
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldPropagateUntypedNonBadRequestWithoutLoggingIt()
    {
        // Arrange
        var client = SetupHttpError(HttpStatusCode.InternalServerError, LegacyErrorJson);
        var (service, _) = SetupSearchService(client);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<ApiException>(() =>
            service.ListSharedDocuments(SearchLocationId, "101", "2025-10-31"));
        Assert.Equal(500, exception.StatusCode);
        Assert.DoesNotContain(_mockLogger.Invocations, invocation => invocation.Arguments[0] is LogLevel.Error);
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldThrowBadRequestException_WhenLocationNotFound()
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");

        var (service, _, mockLocationService, _) = SetupService();

        mockLocationService
            .Setup(l => l.GetLocations(It.IsAny<bool>()))
            .ReturnsAsync([]);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<BadRequestException>(() =>
            service.ListSharedDocuments(locationId, roomCode, date));

        Assert.Equal("location not found.", exception.Message);
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldThrowBadRequestException_WhenLocationShortNameIsNull()
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");

        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = null;
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);

        var (service, _, mockLocationService, _) = SetupService();

        mockLocationService
            .Setup(l => l.GetLocations(It.IsAny<bool>()))
            .ReturnsAsync([location]);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<BadRequestException>(() =>
            service.ListSharedDocuments(locationId, roomCode, date));

        Assert.Equal("location not found.", exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ListSharedDocuments_ShouldThrowBadRequestException_WhenRegionNameIsNullOrEmpty(string regionName)
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");

        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = _faker.Random.AlphaNumeric(5);
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);

        var region = new JCRegion
        {
            RegionId = _faker.Random.Int(1, 10),
            RegionName = regionName,
            RegionLocations = []
        };

        var (service, _, mockLocationService, _) = SetupService();

        mockLocationService
            .Setup(l => l.GetLocations(It.IsAny<bool>()))
            .ReturnsAsync([location]);

        mockLocationService
            .Setup(l => l.GetRegion(It.IsAny<string>()))
            .ReturnsAsync(region);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<BadRequestException>(() =>
            service.ListSharedDocuments(locationId, roomCode, date));

        Assert.Equal("Region not found.", exception.Message);
    }

    [Theory]
    [InlineData("invalid-date")]
    [InlineData("2024-13-01")]
    [InlineData("not a date")]
    public async Task ListSharedDocuments_ShouldThrowBadRequestException_WhenDateFormatIsInvalid(string invalidDate)
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);

        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = _faker.Random.AlphaNumeric(5);
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);

        var region = new JCRegion
        {
            RegionId = _faker.Random.Int(1, 10),
            RegionName = _faker.Address.State(),
            RegionLocations = []
        };

        var (service, _, mockLocationService, _) = SetupService();

        mockLocationService
            .Setup(l => l.GetLocations(It.IsAny<bool>()))
            .ReturnsAsync([location]);

        mockLocationService
            .Setup(l => l.GetRegion(It.IsAny<string>()))
            .ReturnsAsync(region);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<BadRequestException>(() =>
            service.ListSharedDocuments(locationId, roomCode, invalidDate));

        Assert.Equal("Invalid date format.", exception.Message);
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldSetBearerToken_BeforeCallingApi()
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");
        var expectedToken = _faker.Random.AlphaNumeric(50);

        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = _faker.Random.AlphaNumeric(5);
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);

        var region = new JCRegion
        {
            RegionId = _faker.Random.Int(1, 10),
            RegionName = _faker.Address.State(),
            RegionLocations = []
        };

        var tdResults = new List<TDCommon.Clients.DocumentsServices.FileMetadataDto>();

        var (service, mockTdClient, mockLocationService, mockKeycloakService) = SetupService();

        mockLocationService
            .Setup(l => l.GetLocations(It.IsAny<bool>()))
            .ReturnsAsync([location]);

        mockLocationService
            .Setup(l => l.GetRegion(It.IsAny<string>()))
            .ReturnsAsync(region);

        mockKeycloakService
            .Setup(k => k.GetServiceAccountTokenAsync(It.IsAny<KeycloakClientOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedToken);

        mockTdClient
            .Setup(c => c.SearchAsync(
                It.IsAny<TransitoryDocumentSearchRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(tdResults);

        // Act
        await service.ListSharedDocuments(locationId, roomCode, date);

        // Assert
        mockKeycloakService.Verify(k => k.GetServiceAccountTokenAsync(It.IsAny<KeycloakClientOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        mockTdClient.Verify(c => c.SetBearerToken(expectedToken), Times.Once);
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldHandleMultipleDocuments()
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");

        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = _faker.Random.AlphaNumeric(5);
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);

        var region = new JCRegion
        {
            RegionId = _faker.Random.Int(1, 10),
            RegionName = _faker.Address.State(),
            RegionLocations = []
        };

        var tdResults = new List<TDCommon.Clients.DocumentsServices.FileMetadataDto>
        {
            new() {
                FileName = "test1.pdf",
                Extension = ".pdf",
                SizeBytes = 1024,
                CreatedUtc = DateTimeOffset.UtcNow,
                RelativePath = "path/to/test1.pdf",
                MatchedRoomFolder = roomCode
            },
            new() {
                FileName = "test2.docx",
                Extension = ".docx",
                SizeBytes = 2048,
                CreatedUtc = DateTimeOffset.UtcNow.AddHours(-1),
                RelativePath = "path/to/test2.docx",
                MatchedRoomFolder = null
            }
        };

        var (service, _, _, _) = SetupService(tdResults, location, region);

        // Act
        var result = await service.ListSharedDocuments(locationId, roomCode, date);

        // Assert
        var resultList = result.Documents;
        Assert.Equal(2, resultList.Count);
        Assert.Equal("test1.pdf", resultList[0].FileName);
        Assert.Equal("test2.docx", resultList[1].FileName);
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldUseCachedResult_ForSameSearchParameters()
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");

        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = _faker.Random.AlphaNumeric(5);
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);

        var region = new JCRegion
        {
            RegionId = _faker.Random.Int(1, 10),
            RegionName = _faker.Address.State(),
            RegionLocations = []
        };

        var tdResults = new List<TDCommon.Clients.DocumentsServices.FileMetadataDto>
        {
            new() {
                FileName = "test.pdf",
                Extension = ".pdf",
                SizeBytes = 1024,
                CreatedUtc = DateTimeOffset.UtcNow,
                RelativePath = "path/to/test.pdf",
                MatchedRoomFolder = roomCode
            }
        };

        var (service, mockTdClient, mockLocationService, mockKeycloakService) = SetupService(tdResults, location, region);

        // Act
        var firstResult = await service.ListSharedDocuments(locationId, roomCode, date);
        var secondResult = await service.ListSharedDocuments(locationId, roomCode, date);

        // Assert
        Assert.NotNull(firstResult);
        Assert.NotNull(secondResult);
        Assert.False(firstResult.IsCached);
        Assert.True(secondResult.IsCached);
        Assert.Equal(firstResult.RetrievedAtUtc, secondResult.RetrievedAtUtc);
        Assert.Single(secondResult.Documents);

        mockKeycloakService.Verify(k => k.GetServiceAccountTokenAsync(It.IsAny<KeycloakClientOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        mockLocationService.Verify(l => l.GetLocations(It.IsAny<bool>()), Times.Once);
        mockLocationService.Verify(l => l.GetRegion(It.IsAny<string>()), Times.Once);
        mockTdClient.Verify(c => c.SearchAsync(It.IsAny<TransitoryDocumentSearchRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldRefreshOnlyTheRequestedCachedSearch()
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");
        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = _faker.Random.AlphaNumeric(5);
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);
        var region = new JCRegion
        {
            RegionId = _faker.Random.Int(1, 10),
            RegionName = _faker.Address.State(),
            RegionLocations = []
        };

        var (service, mockTdClient, _, _) = SetupService([], location, region);

        // Act
        var initialResult = await service.ListSharedDocuments(locationId, roomCode, date);
        var refreshedResult = await service.ListSharedDocuments(locationId, roomCode, date, forceRefresh: true);

        // Assert
        Assert.False(refreshedResult.IsCached);
        Assert.True(refreshedResult.RetrievedAtUtc >= initialResult.RetrievedAtUtc);
        mockTdClient.Verify(
            client => client.SearchAsync(
                It.IsAny<TransitoryDocumentSearchRequest>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task ListSharedDocuments_ShouldNotCacheFailedForceRefresh()
    {
        // Arrange
        var locationId = _faker.Random.AlphaNumeric(5);
        var roomCode = _faker.Random.AlphaNumeric(3);
        var date = _faker.Date.Recent().ToString("yyyy-MM-dd");
        var location = Scv.Models.Location.Location.Create(
            _faker.Address.City(),
            locationId,
            locationId,
            true,
            []);
        location.ShortName = _faker.Random.AlphaNumeric(5);
        location.AgencyIdentifierCd = _faker.Random.AlphaNumeric(3);
        var region = new JCRegion
        {
            RegionId = _faker.Random.Int(1, 10),
            RegionName = _faker.Address.State(),
            RegionLocations = []
        };
        var (service, mockTdClient, _, _) = SetupService([], location, region);
        mockTdClient
            .SetupSequence(client => client.SearchAsync(
                It.IsAny<TransitoryDocumentSearchRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([])
            .ThrowsAsync(new InvalidOperationException("Search failed."))
            .ReturnsAsync([]);

        // Act
        await service.ListSharedDocuments(locationId, roomCode, date);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ListSharedDocuments(locationId, roomCode, date, forceRefresh: true));
        var resultAfterFailure = await service.ListSharedDocuments(locationId, roomCode, date);

        // Assert
        Assert.False(resultAfterFailure.IsCached);
        mockTdClient.Verify(
            client => client.SearchAsync(
                It.IsAny<TransitoryDocumentSearchRequest>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(3));
    }

    #endregion

    #region DownloadFile Tests

    [Fact]
    public async Task DownloadFile_ShouldReturnFileStreamResponse_WhenFileExists()
    {
        // Arrange
        var path = "/path/to/file.pdf";
        var fileName = "file.pdf";
        var contentType = "application/pdf";
        var stream = new System.IO.MemoryStream(_faker.Random.Bytes(100));
        var headers = new Dictionary<string, IEnumerable<string>>
        {
            { "Content-Disposition", new[] { $"attachment; filename=\"{fileName}\"" } },
            { "Content-Type", new[] { contentType } }
        };

        var fileResponse = new FileResponse(200, headers, stream, null, null);

        var (service, mockTdClient, _, _) = SetupService();

        mockTdClient
            .Setup(c => c.ContentAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileResponse);

        // Act
        var result = await service.DownloadFile(path);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(fileName, result.FileName);
        Assert.Equal(contentType, result.ContentType);
        Assert.Equal(stream, result.Stream);
    }

    [Fact]
    public async Task DownloadFile_ShouldReadFromEfsPath_WhenHeaderIsPresent()
    {
        // Arrange
        var path = "Interior\\Kelowna\\1. January\\8\\010\\Dill, Pickle_R4_Multi_NEL_BailPkg.pdf";
        var fileName = "Dill, Pickle_R4_Multi_NEL_BailPkg.pdf";
        var contentType = "application/pdf";

        var efsFilePath = System.IO.Path.GetTempFileName();
        var expectedBytes = _faker.Random.Bytes(128);
        await System.IO.File.WriteAllBytesAsync(efsFilePath, expectedBytes);

        var jsonEnvelopeStream = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"message\":\"File saved to EFS due to size limit\",\"filePath\":\"" + efsFilePath + "\"}"));
        var headers = new Dictionary<string, IEnumerable<string>>
        {
            { "Content-Disposition", [ $"attachment; filename=\"{fileName}\"" ] },
            { "Content-Type", [ contentType ] },
            { "X-EFS-File-Path", [ efsFilePath ] }
        };

        var fileResponse = new FileResponse(200, headers, jsonEnvelopeStream, null, null);

        var (service, mockTdClient, _, _) = SetupService();

        mockTdClient
            .Setup(c => c.ContentAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileResponse);

        // Act
        var result = await service.DownloadFile(path);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(fileName, result.FileName);
        Assert.Equal(contentType, result.ContentType);

        using var readBack = new System.IO.MemoryStream();
        await result.Stream.CopyToAsync(readBack);
        Assert.Equal(expectedBytes, readBack.ToArray());

        result.Stream.Dispose();
        Assert.False(System.IO.File.Exists(efsFilePath));
    }

    [Fact]
    public async Task DownloadFile_ShouldExtractFileName_FromContentDispositionHeader()
    {
        // Arrange
        var path = "/path/to/file.pdf";
        var expectedFileName = "test-document.pdf";
        var stream = new System.IO.MemoryStream(_faker.Random.Bytes(100));
        var headers = new Dictionary<string, IEnumerable<string>>
        {
            { "Content-Disposition", new[] { $"attachment; filename=\"{expectedFileName}\"" } },
            { "Content-Type", value }
        };

        var fileResponse = new FileResponse(200, headers, stream, null, null);

        var (service, mockTdClient, _, _) = SetupService();

        mockTdClient
            .Setup(c => c.ContentAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileResponse);

        // Act
        var result = await service.DownloadFile(path);

        // Assert
        Assert.Equal(expectedFileName, result.FileName);
    }

    [Fact]
    public async Task DownloadFile_ShouldHandleUtf8EncodedFileName()
    {
        // Arrange
        var path = "/path/to/file.pdf";
        var expectedFileName = "test file with spaces.pdf";
        var encodedFileName = Uri.EscapeDataString(expectedFileName);
        var stream = new System.IO.MemoryStream(_faker.Random.Bytes(100));
        var headers = new Dictionary<string, IEnumerable<string>>
        {
            { "Content-Disposition", new[] { $"attachment; filename*=UTF-8''{encodedFileName}" } },
            { "Content-Type", value }
        };

        var fileResponse = new FileResponse(200, headers, stream, null, null);

        var (service, mockTdClient, _, _) = SetupService();

        mockTdClient
            .Setup(c => c.ContentAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileResponse);

        // Act
        var result = await service.DownloadFile(path);

        // Assert
        Assert.Equal(expectedFileName, result.FileName);
    }

    [Fact]
    public async Task DownloadFile_ShouldFallbackToPathFileName_WhenNoContentDispositionHeader()
    {
        // Arrange
        var path = "/path/to/fallback-file.pdf";
        var stream = new System.IO.MemoryStream(_faker.Random.Bytes(100));
        var headers = new Dictionary<string, IEnumerable<string>>
        {
            { "Content-Type", valueArray }
        };

        var fileResponse = new FileResponse(200, headers, stream, null, null);

        var (service, mockTdClient, _, _) = SetupService();

        mockTdClient
            .Setup(c => c.ContentAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileResponse);

        // Act
        var result = await service.DownloadFile(path);

        // Assert
        Assert.Equal("fallback-file.pdf", result.FileName);
    }

    [Fact]
    public async Task DownloadFile_ShouldExtractContentType_FromHeaders()
    {
        // Arrange
        var path = "/path/to/file.docx";
        var expectedContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        var stream = new System.IO.MemoryStream(_faker.Random.Bytes(100));
        var headers = new Dictionary<string, IEnumerable<string>>
        {
            { "Content-Disposition", valueArray0 },
            { "Content-Type", new[] { expectedContentType } }
        };

        var fileResponse = new FileResponse(200, headers, stream, null, null);

        var (service, mockTdClient, _, _) = SetupService();

        mockTdClient
            .Setup(c => c.ContentAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileResponse);

        // Act
        var result = await service.DownloadFile(path);

        // Assert
        Assert.Equal(expectedContentType, result.ContentType);
    }

    [Fact]
    public async Task DownloadFile_ShouldStripCharsetFromContentType()
    {
        // Arrange
        var path = "/path/to/file.txt";
        var stream = new System.IO.MemoryStream(_faker.Random.Bytes(100));
        var headers = new Dictionary<string, IEnumerable<string>>
        {
            { "Content-Disposition", valueArray0 },
            { "Content-Type", valueArray }
        };

        var fileResponse = new FileResponse(200, headers, stream, null, null);

        var (service, mockTdClient, _, _) = SetupService();

        mockTdClient
            .Setup(c => c.ContentAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileResponse);

        // Act
        var result = await service.DownloadFile(path);

        // Assert
        Assert.Equal("text/plain", result.ContentType);
    }

    [Fact]
    public async Task DownloadFile_ShouldDefaultToOctetStream_WhenNoContentTypeHeader()
    {
        // Arrange
        var path = "/path/to/file.bin";
        var stream = new System.IO.MemoryStream(_faker.Random.Bytes(100));
        var headers = new Dictionary<string, IEnumerable<string>>
        {
            { "Content-Disposition", valueArray0 }
        };

        var fileResponse = new FileResponse(200, headers, stream, null, null);

        var (service, mockTdClient, _, _) = SetupService();

        mockTdClient
            .Setup(c => c.ContentAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileResponse);

        // Act
        var result = await service.DownloadFile(path);

        // Assert
        Assert.Equal("application/octet-stream", result.ContentType);
    }

    [Theory]
    [InlineData(400, typeof(BadRequestException), "Invalid file path: " + LegacyErrorDetail)]
    [InlineData(401, typeof(NotAuthorizedException), "Unauthorized access to file")]
    [InlineData(403, typeof(NotAuthorizedException), "Access to file is forbidden")]
    [InlineData(404, typeof(NotFoundException), "File not found")]
    public async Task DownloadFile_ShouldThrowAppropriateException_WhenApiReturnsError(
        int statusCode, Type exceptionType, string expectedMessagePart)
    {
        // Arrange
        var path = "/path/to/file.pdf";

        var (service, mockTdClient, _, _) = SetupService();

        mockTdClient
            .Setup(c => c.ContentAsync(path, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ApiException<string>(
                "P-drive error",
                statusCode,
                LegacyErrorJson,
                new Dictionary<string, IEnumerable<string>>(),
                LegacyErrorDetail,
                null));

        // Act & Assert
        var exception = await Assert.ThrowsAsync(exceptionType, () => service.DownloadFile(path));
        Assert.Contains(expectedMessagePart, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(ValidationErrorJson)]
    [InlineData(LegacyErrorJson)]
    [InlineData("null")]
    public async Task DownloadFile_ShouldTranslateGeneratedBadRequestWithoutExposingResponse(string json)
    {
        // Arrange
        const string path = "/path/to/file.pdf";
        var client = SetupHttpError(HttpStatusCode.BadRequest, json);
        var (service, _, _, _) = SetupService(tdClient: client);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<BadRequestException>(() => service.DownloadFile(path));
        Assert.Equal("Invalid file path.", exception.Message);
        Assert.Null(exception.InnerException);
        VerifyErrorLog($"API Exception when downloading file from path: {path}. Status: 400");
    }

    [Fact]
    public async Task DownloadFile_ShouldPropagateUntypedNonBadRequest()
    {
        // Arrange
        var client = SetupHttpError(HttpStatusCode.InternalServerError, LegacyErrorJson);
        var (service, _, _, _) = SetupService(tdClient: client);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<ApiException>(() => service.DownloadFile("/path/to/file.pdf"));
        Assert.Equal(500, exception.StatusCode);
        Assert.DoesNotContain(_mockLogger.Invocations, invocation => invocation.Arguments[0] is LogLevel.Error);
    }

    [Fact]
    public async Task DownloadFile_ShouldThrowBadRequestException_ForUnhandledStatusCodes()
    {
        // Arrange
        var path = "/path/to/file.pdf";
        var errorMessage = _faker.Lorem.Sentence();

        var (service, mockTdClient, _, _) = SetupService();

        mockTdClient
            .Setup(c => c.ContentAsync(path, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ApiException<string>(
                errorMessage,
                500,
                errorMessage,
                new Dictionary<string, IEnumerable<string>>(),
                errorMessage,
                null));

        // Act & Assert
        var exception = await Assert.ThrowsAsync<BadRequestException>(() => service.DownloadFile(path));
        Assert.Contains("Failed to download file", exception.Message);
    }

    [Fact]
    public async Task DownloadFile_ShouldSetBearerToken_BeforeDownloading()
    {
        // Arrange
        var path = "/path/to/file.pdf";
        var expectedToken = _faker.Random.AlphaNumeric(50);
        var stream = new System.IO.MemoryStream(_faker.Random.Bytes(100));
        var headers = new Dictionary<string, IEnumerable<string>>
        {
            { "Content-Disposition", valueArray0 },
            { "Content-Type", valueArray }
        };

        var fileResponse = new FileResponse(200, headers, stream, null, null);

        var (service, mockTdClient, _, mockKeycloakService) = SetupService();

        mockKeycloakService
            .Setup(k => k.GetServiceAccountTokenAsync(It.IsAny<KeycloakClientOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedToken);

        mockTdClient
            .Setup(c => c.ContentAsync(path, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileResponse);

        // Act
        await service.DownloadFile(path);

        // Assert
        mockKeycloakService.Verify(k => k.GetServiceAccountTokenAsync(It.IsAny<KeycloakClientOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        mockTdClient.Verify(c => c.SetBearerToken(expectedToken), Times.Once);
    }

    #endregion
}
