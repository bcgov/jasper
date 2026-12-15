using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using JCCommon.Clients.LocationServices;
using JCCommon.Clients.LookupCodeServices;
using LazyCache;
using Mapster;
using MapsterMapper;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Moq.Protected;
using Newtonsoft.Json;
using PCSSCommon.Clients.ConfigurationServices;
using PCSSCommon.Clients.GlobalNonSittingDaysServicesClient;
using PCSSCommon.Clients.JudicialCalendarServices;
using PCSSCommon.Clients.ReportServices;
using PCSSCommon.Clients.SearchDateServices;
using Scv.Api.Documents;
using Scv.Api.Infrastructure.Authentication;
using Scv.Api.Infrastructure.Mappings;
using Scv.Api.Infrastructure.Options;
using Scv.Api.Jobs;
using Scv.Api.Processors;
using Scv.Api.Services;
using Scv.Api.Services.Files;
using Scv.Core.Helpers;
using Scv.Db.Contants;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models;
using TDCommon.Clients.DocumentsServices;
using tests.api.Fixtures;
using Xunit;
using PcssAuth = PCSSCommon.Clients.AuthorizationServices;
using PcssFileClient = PCSSCommon.Clients.FileDetailServices.FileDetailClient;
using PcssLocationClient = PCSSCommon.Clients.LocationServices.LocationServicesClient;
using PcssLookupClient = PCSSCommon.Clients.LookupServices.LookupServicesClient;
using PcssLocation = PCSSCommon.Models.Location;

namespace tests.api.Services;

public class ServiceCacheExpirationTests : ServiceTestBase, IDisposable
{
    private const int ApplicationDefaultSeconds = 300;
    private const int FileMinutes = 17;
    private const int LocationMinutes = 23;
    private const int LookupMinutes = 31;
    private const int UserMinutes = 11;
    private const int DocumentSearchMinutes = 41;
    private const string LocationKey = "LocationsFalse";
    private const string SnapshotKey = "PCSS:Users";

    private readonly CacheTestStore _store = new();
    private readonly Mock<HttpMessageHandler> _jcLocationHandler = new(MockBehavior.Strict);
    private readonly HttpClient _jcLocationHttpClient;
    private readonly ServiceProvider _provider;
    private readonly Mock<PcssLocationClient> _locations;
    private readonly Mock<PcssAuth.AuthorizationServicesClient> _authorization;
    private readonly Mock<FileServicesClient> _files;

    public ServiceCacheExpirationTests()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["LAZY_CACHE_DEFAULT_DURATION_SECONDS"] = ApplicationDefaultSeconds.ToString(),
            ["Caching:UserExpiryMinutes"] = UserMinutes.ToString(),
            ["Caching:FileExpiryMinutes"] = FileMinutes.ToString(),
            ["Caching:LocationExpiryMinutes"] = LocationMinutes.ToString(),
            ["Caching:LookupExpiryMinutes"] = LookupMinutes.ToString(),
            ["Caching:TdSearchExpiryMinutes"] = DocumentSearchMinutes.ToString(),
            ["Request:ApplicationCd"] = "TEST",
            ["Request:AgencyIdentifierId"] = "1",
            ["Request:PartId"] = "2",
            ["ExcludeDocumentTypeCodesForCounsel"] = "TEST"
        }).Build();

        _jcLocationHandler.Protected().Setup("Dispose", ItExpr.Is<bool>(disposing => disposing)).CallBase();
        _jcLocationHttpClient = new HttpClient(_jcLocationHandler.Object) { BaseAddress = new Uri("https://locations.example.test/") };
        SetupLocationResponse("/locations?returnActive=true&returnInactive=true", new[]
        {
            new CodeValue { CodeType = "AGENCY", Code = "7", ShortDesc = "VAN", LongDesc = "Vancouver", Flex = "Y" }
        });
        _locations = new Mock<PcssLocationClient>(MockBehavior.Strict, HttpClient);
        _locations.Setup(client => client.GetLocationsAsync())
            .ReturnsAsync([new PcssLocation { JustinAgenId = 7, LocationId = 42, LocationSNm = "Vancouver", ActiveYn = "Y" }]);
        _authorization = new Mock<PcssAuth.AuthorizationServicesClient>(MockBehavior.Strict, HttpClient);
        _files = new Mock<FileServicesClient>(MockBehavior.Strict, HttpClient);
        _files.Setup(client => client.FilesCourtCalendarDetailsByDayAsync("1", "2", "TEST", "7", It.IsAny<string>(), "A"))
            .ReturnsAsync(new CourtCalendarDetailByDay { ResponseCd = "0", Appearance = [] });
        _files.Setup(client => client.FilesCourtlistAsync("1", "2", "TEST", "7", "A", "2026-01-02", "CV", "123"))
            .ReturnsAsync(new JCCommon.Clients.FileServices.CourtList { CivilCourtList = [], CriminalCourtList = [] });
        _files.Setup(client => client.FilesCivilGetAsync("1", "2", "TEST", "123"))
            .ReturnsAsync(new CivilFileDetailResponse { HomeLocationAgenId = "7", Document = [] });
        _files.Setup(client => client.FilesCriminalFilecontentAsync("1", "2", "TEST", null, null, null, null, "123"))
            .ReturnsAsync(new CriminalFileContent { AccusedFile = [] });

        var mapping = new TypeAdapterConfig();
        mapping.Apply(new LocationMapping());
        mapping.Apply(new AccessControlManagementMapping());
        mapping.Apply(new TransitoryDocumentsMapping());
        var constants = new Mock<IRepositoryBase<Constant>>(MockBehavior.Strict);
        constants.Setup(repo => repo.GetAllAsync()).ReturnsAsync([]);
        var documents = new Mock<ITransitoryDocumentsClientService>(MockBehavior.Strict);
        documents.Setup(client => client.SetBearerToken("test-token"));
        documents.Setup(client => client.SearchAsync(It.IsAny<TransitoryDocumentSearchRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var token = new Mock<IKeycloakTokenService>(MockBehavior.Strict);
        token.Setup(service => service.GetServiceAccountTokenAsync(It.IsAny<KeycloakClientOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("test-token");

        var services = new ServiceCollection();
        services.AddLazyCache(_ => _store.CreateCache(configuration.GetValue<int>("LAZY_CACHE_DEFAULT_DURATION_SECONDS")));
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<TimeProvider>(_store);
        services.AddSingleton<IMapper>(new Mapper(mapping));
        services.AddSingleton(new ClaimsPrincipal());
        services.AddSingleton(constants.Object);
        services.AddSingleton(new LocationServicesClient(_jcLocationHttpClient));
        services.AddSingleton(_locations.Object);
        services.AddSingleton(_authorization.Object);
        services.AddSingleton<PcssAuth.IAuthorizationServicesClient>(_authorization.Object);
        services.AddSingleton(_files.Object);
        services.AddSingleton(new LookupCodeServicesClient(HttpClient));
        services.AddSingleton(new PcssLookupClient(HttpClient));
        services.AddSingleton(new PcssFileClient(HttpClient));
        services.AddSingleton(new SearchDateClient(HttpClient));
        services.AddSingleton(new ReportServicesClient(HttpClient));
        services.AddSingleton(new JudicialCalendarServicesClient(HttpClient));
        services.AddSingleton(new ConfigurationServicesClient(HttpClient));
        services.AddSingleton(new GlobalNonSittingDaysServicesClient(HttpClient));
        services.AddSingleton(Mock.Of<IDocumentConverter>());
        services.AddSingleton(documents.Object);
        services.AddSingleton(token.Object);
        services.AddSingleton(Options.Create(new TdKeycloakClientOptions()));
        services.AddScoped<ConfigurationService>();
        services.AddScoped<IDocumentCategoryService, DocumentCategoryService>();
        services.AddScoped<IPcssConfigService, PcssConfigService>();
        services.AddScoped<LookupService>();
        services.AddScoped<LocationService>();
        services.AddScoped<ILocationService>(provider => provider.GetRequiredService<LocationService>());
        services.AddScoped<FilesService>();
        services.AddScoped<CourtListService>();
        services.AddSingleton<JudicialCalendarService>();
        services.AddScoped<AuthorizationService>();
        services.AddScoped<IPcssAuthorizationService, PcssAuthorizationService>();
        services.AddScoped<TransitoryDocumentsService>();
        services.AddTransient<IRecurringJob, PrimePcssUserCacheJob>();
        _provider = services.BuildServiceProvider();
    }

    [Theory]
    [InlineData(typeof(AuthorizationService))]
    [InlineData(typeof(CourtListService))]
    [InlineData(typeof(FilesService))]
    [InlineData(typeof(JudicialCalendarService))]
    [InlineData(typeof(LocationService))]
    [InlineData(typeof(LookupService))]
    public async Task ConstructingService_PreservesApplicationDefaultForConfigurationEntries(Type serviceType)
    {
        using var request = _provider.CreateScope();
        var configurationService = request.ServiceProvider.GetRequiredService<ConfigurationService>();
        _ = request.ServiceProvider.GetRequiredService(serviceType);

        var beforeWrite = DateTimeOffset.UtcNow;
        await configurationService.GetConfigurationAsync();

        AssertLifetime(nameof(ConfigurationService), TimeSpan.FromSeconds(ApplicationDefaultSeconds), beforeWrite);
    }

    [Fact]
    public async Task CourtListAsync_CachesLocationsWithTheLocationDuration()
    {
        using var request = _provider.CreateScope();
        var courtList = request.ServiceProvider.GetRequiredService<CourtListService>();

        var beforeWrite = DateTimeOffset.UtcNow;
        await ReadCourtList(courtList);

        AssertLifetime(LocationKey, TimeSpan.FromMinutes(LocationMinutes), beforeWrite);
    }

    [Fact]
    public async Task GetLocations_AfterAnotherRequestResolvesCourtList_RetainsLocationDuration()
    {
        using var locationRequest = _provider.CreateScope();
        using var courtListRequest = _provider.CreateScope();
        var locations = locationRequest.ServiceProvider.GetRequiredService<LocationService>();
        Assert.Same(locationRequest.ServiceProvider.GetRequiredService<IAppCache>(),
            courtListRequest.ServiceProvider.GetRequiredService<IAppCache>());
        _ = courtListRequest.ServiceProvider.GetRequiredService<CourtListService>();

        var beforeWrite = DateTimeOffset.UtcNow;
        Assert.Single(await locations.GetLocations());

        AssertLifetime(LocationKey, TimeSpan.FromMinutes(LocationMinutes), beforeWrite);
    }

    [Fact]
    public async Task CourtListAsync_AfterAnotherRequestResolvesLookup_RetainsFileDuration()
    {
        _files.Setup(client => client.FilesCourtCalendarDetailsByDayAsync("1", "2", "TEST", "7", It.IsAny<string>(), "A"))
            .ReturnsAsync(new CourtCalendarDetailByDay
            {
                ResponseCd = "0",
                Appearance =
                [
                    new() { CourtDivisionCd = CourtCalendarDetailAppearanceCourtDivisionCd.I, PhysicalFileId = "123" },
                    new() { CourtDivisionCd = CourtCalendarDetailAppearanceCourtDivisionCd.R, MdocJustinNo = "456" }
                ]
            });
        _files.Setup(client => client.FilesCivilAppearancesAsync("1", "2", "TEST", It.IsAny<FutureYN?>(), It.IsAny<HistoryYN?>(), "123"))
            .ReturnsAsync(new CivilFileAppearancesResponse());
        _files.Setup(client => client.FilesCriminalAppearancesAsync("1", "2", "TEST", It.IsAny<FutureYN?>(), It.IsAny<HistoryYN?>(), "456"))
            .ReturnsAsync(new CriminalFileAppearancesResponse());
        _files.Setup(client => client.FilesCriminalGetAsync("1", "2", "TEST", "456"))
            .ReturnsAsync(new CriminalFileDetailResponse());
        using var courtListRequest = _provider.CreateScope();
        using var lookupRequest = _provider.CreateScope();
        var courtList = courtListRequest.ServiceProvider.GetRequiredService<CourtListService>();
        _ = lookupRequest.ServiceProvider.GetRequiredService<LookupService>();

        var beforeWrite = DateTimeOffset.UtcNow;
        await ReadCourtList(courtList);

        var duration = TimeSpan.FromMinutes(FileMinutes);
        AssertLifetime("CourtCalendarDetails-7-A-2026-01-02-123-1", duration, beforeWrite);
        AssertLifetime("CourtList-7-A-2026-01-02-123-1", duration, beforeWrite);
        AssertLifetime("CivilFileDetail-123-1", duration, beforeWrite);
        AssertLifetime("CriminalFileDetail-456-1", duration, beforeWrite);
    }

    [Theory]
    [InlineData(true, "CivilFileDetail-123-1")]
    [InlineData(false, "CriminalFileContent-123-1")]
    public async Task FileOperations_AfterAnotherRequestResolvesLocation_RetainFileDuration(bool civil, string key)
    {
        using var filesRequest = _provider.CreateScope();
        using var locationRequest = _provider.CreateScope();
        var files = filesRequest.ServiceProvider.GetRequiredService<FilesService>();
        _ = locationRequest.ServiceProvider.GetRequiredService<LocationService>();

        var beforeWrite = DateTimeOffset.UtcNow;
        if (civil)
        {
            await files.Civil.DetailedAppearanceDocuments("123", "456");
        }
        else
        {
            await files.Criminal.AppearanceDetailDocuments("123", "456");
        }

        AssertLifetime(key, TimeSpan.FromMinutes(FileMinutes), beforeWrite);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CriminalFileContent_BinderAndFileService_ShareOriginalDeadline(bool binderRunsFirst)
    {
        const string fileId = "123";
        const string agencyId = "1";
        const string participantId = "2";
        const string profileSequence = "7";
        const string cacheKey = "CriminalFileContent-123-1";
        var accusedFile = new CfcAccusedFile { MdocJustinNo = fileId, PartId = participantId, ProfSeqNo = profileSequence };
        var response = new CriminalFileContent { AccusedFile = [accusedFile] };
        _files.Setup(client => client.FilesCriminalFilecontentAsync(agencyId, participantId, "TEST", null, null, null, null, fileId))
            .ReturnsAsync(response);

        using var scope = _provider.CreateScope();
        var services = scope.ServiceProvider;
        var files = services.GetRequiredService<FilesService>();
        _ = services.GetRequiredService<LookupService>();
        var cache = services.GetRequiredService<IAppCache>();
        var converter = services.GetRequiredService<IDocumentConverter>();
        Mock.Get(converter).Setup(service => service.GetCriminalDocuments(accusedFile)).ReturnsAsync([]);

        var user = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(CustomClaimTypes.JcAgencyCode, agencyId),
            new Claim(CustomClaimTypes.JcParticipantId, participantId)
        ]));
        var binder = new BinderDto
        {
            Labels =
            {
                [LabelConstants.PHYSICAL_FILE_ID] = fileId,
                [LabelConstants.PARTICIPANT_ID] = participantId
            }
        };
        var processor = new KeyDocumentsBinderProcessor(_files.Object, user, basicValidator: null, binder, cache,
            NullLogger.Instance, services.GetRequiredService<IConfiguration>(), converter, services.GetRequiredService<IMapper>());

        var beforeWrite = _store.UtcNow = DateTimeOffset.UtcNow;
        if (binderRunsFirst)
            await ReadBinder();
        else
            await ReadFileService();

        var entry = AssertLifetime(cacheKey, TimeSpan.FromMinutes(FileMinutes), beforeWrite);
        var deadline = entry.AbsoluteExpiration.Value;
        _store.UtcNow = deadline.AddTicks(-1);

        await ReadBinder();
        await ReadFileService();
        Assert.Same(response, await cache.GetAsync<CriminalFileContent>(cacheKey));
        Assert.Same(entry, Assert.Single(_store.Writes));
        _files.Verify(client => client.FilesCriminalFilecontentAsync(agencyId, participantId, "TEST", null, null, null, null, fileId), Times.Once);

        _store.UtcNow = deadline;
        Assert.False(_store.TryGetValue(cacheKey, out _));

        async Task ReadBinder()
        {
            Assert.True((await processor.ProcessAsync()).Succeeded);
            Assert.Equal(profileSequence, binder.Labels[LabelConstants.PROF_SEQ_NUMBER]);
        }

        async Task ReadFileService()
        {
            Assert.NotNull(await files.Criminal.AppearanceDetailDocuments(fileId, participantId));
        }
    }

    [Fact]
    public async Task GetCourtLevelDescription_AfterAnotherRequestResolvesFiles_RetainsLookupDuration()
    {
        SetupMockResponse(HttpStatusCode.OK, new[]
        {
            new LookupCode { CodeType = "LEVEL", Code = "P", ShortDesc = "Provincial", LongDesc = "Provincial", Flex = "" }
        });
        using var lookupRequest = _provider.CreateScope();
        using var filesRequest = _provider.CreateScope();
        var lookup = lookupRequest.ServiceProvider.GetRequiredService<LookupService>();
        _ = filesRequest.ServiceProvider.GetRequiredService<FilesService>();

        var beforeWrite = DateTimeOffset.UtcNow;
        Assert.Equal("Provincial", await lookup.GetCourtLevelDescription("P"));

        AssertLifetime("CourtLevels", TimeSpan.FromMinutes(LookupMinutes), beforeWrite);
    }

    [Fact]
    public async Task LegacyGetUsers_AfterAnotherServiceIsConstructed_RetainsUserDuration()
    {
        _authorization.Setup(client => client.GetUsersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PcssAuth.UserItem { GUID = "legacy-user" }]);
        using var request = _provider.CreateScope();
        var authorization = request.ServiceProvider.GetRequiredService<AuthorizationService>();
        _ = request.ServiceProvider.GetRequiredService<LocationService>();

        var beforeWrite = DateTimeOffset.UtcNow;
        Assert.Single(await authorization.GetUsers());

        AssertLifetime("Users", TimeSpan.FromMinutes(UserMinutes), beforeWrite);
    }

    [Theory]
    [InlineData(typeof(IPcssAuthorizationService))]
    [InlineData(typeof(IRecurringJob))]
    public async Task ResolvingPcssAuthorizationOrPrimingJob_PreservesApplicationDefault(Type serviceType)
    {
        using var request = _provider.CreateScope();
        using var pcssScope = _provider.CreateScope();
        var configurationService = request.ServiceProvider.GetRequiredService<ConfigurationService>();
        _ = pcssScope.ServiceProvider.GetRequiredService(serviceType);

        var beforeWrite = DateTimeOffset.UtcNow;
        await configurationService.GetConfigurationAsync();

        AssertLifetime(nameof(ConfigurationService), TimeSpan.FromSeconds(ApplicationDefaultSeconds), beforeWrite);
    }

    [Fact]
    public async Task ExistingLocationEntry_ExpiresAtOriginalDeadlineAfterCacheHitsAndUnrelatedConstruction()
    {
        using var request = _provider.CreateScope();
        using var filesRequest = _provider.CreateScope();
        var locations = request.ServiceProvider.GetRequiredService<LocationService>();
        var beforeWrite = DateTimeOffset.UtcNow;
        var original = await locations.GetLocations();
        var entry = AssertLifetime(LocationKey, TimeSpan.FromMinutes(LocationMinutes), beforeWrite);
        var deadline = entry.AbsoluteExpiration.Value;

        _ = filesRequest.ServiceProvider.GetRequiredService<FilesService>();
        _store.UtcNow = deadline.AddMinutes(-1);

        Assert.Same(original, await locations.GetLocations());
        _locations.Verify(client => client.GetLocationsAsync(), Times.Once);
        _store.UtcNow = deadline;
        Assert.False(_store.TryGetValue(entry.Key, out _));
    }

    [Fact]
    public async Task ListSharedDocuments_PreservesExplicitExpirationAfterUnrelatedConstruction()
    {
        SetupLocationResponse("/locations/VAN/region", new Region { RegionId = 1, RegionName = "Vancouver" });
        using var request = _provider.CreateScope();
        using var filesRequest = _provider.CreateScope();
        var documents = request.ServiceProvider.GetRequiredService<TransitoryDocumentsService>();
        _ = filesRequest.ServiceProvider.GetRequiredService<FilesService>();

        var beforeWrite = DateTimeOffset.UtcNow;
        var result = await documents.ListSharedDocuments("42", "A", "2026-01-02");

        Assert.False(result.IsCached);
        AssertLifetime("TdSearch::42::A::2026-01-02", TimeSpan.FromMinutes(DocumentSearchMinutes), beforeWrite);
    }

    [Fact]
    public async Task PcssSnapshot_PreservesFreshnessAndFallbackDeadlineAfterUnrelatedConstruction()
    {
        using var request = _provider.CreateScope();
        using var lookupRequest = _provider.CreateScope();
        var authorization = request.ServiceProvider.GetRequiredService<IPcssAuthorizationService>();
        var user = new PcssAuth.UserItem { GUID = "pcss-user", UserId = 42 };
        _authorization.SetupSequence(client => client.GetUsersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([user])
            .ThrowsAsync(new PcssAuth.ApiException("Gateway timeout", 504, null, new Dictionary<string, IEnumerable<string>>(), null))
            .ThrowsAsync(new PcssAuth.ApiException("Gateway timeout", 504, null, new Dictionary<string, IEnumerable<string>>(), null));
        var freshUntil = _store.UtcNow.AddMinutes(UserMinutes);
        var fallbackUntil = freshUntil.AddHours(8);
        _ = lookupRequest.ServiceProvider.GetRequiredService<LookupService>();

        Assert.Same(user, Assert.Single(await authorization.GetUsers()));
        Assert.Equal(fallbackUntil, Assert.Single(_store.Writes).AbsoluteExpiration);
        _store.UtcNow = freshUntil.AddTicks(-1);
        Assert.Equal(new PcssUserMatch(user), await authorization.GetUserByGuid(user.GUID));
        _authorization.Verify(client => client.GetUsersAsync(It.IsAny<CancellationToken>()), Times.Once);

        _store.UtcNow = freshUntil;
        Assert.Equal(new PcssUserMatch(user, UsedFallback: true), await authorization.GetUserByGuid(user.GUID));
        _store.UtcNow = fallbackUntil.AddTicks(-1);
        Assert.True(_store.TryGetValue(SnapshotKey, out _));
        _store.UtcNow = fallbackUntil;
        Assert.False(_store.TryGetValue(SnapshotKey, out _));
        await Assert.ThrowsAsync<PcssAuth.ApiException>(() => authorization.GetUserByGuid(user.GUID));
    }

    private static Task ReadCourtList(CourtListService courtList) =>
        courtList.CourtListAsync("7", "A", new DateTime(2026, 1, 2), "CV", "123", "P");

    private void SetupLocationResponse(string pathAndQuery, object response)
    {
        var json = JsonConvert.SerializeObject(response);
        _jcLocationHandler.Protected().Setup<Task<HttpResponseMessage>>("SendAsync",
                ItExpr.Is<HttpRequestMessage>(request =>
                    request.Method == HttpMethod.Get && request.RequestUri.PathAndQuery == pathAndQuery),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }

    private ICacheEntry AssertLifetime(string key, TimeSpan duration, DateTimeOffset beforeWrite)
    {
        var entry = Assert.Single(_store.Writes, entry => Equals(entry.Key, key));
        Assert.True(_store.TryGetValue(key, out _));
        _store.AssertAbsoluteLifetime(entry, duration, beforeWrite);
        return entry;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _store.Dispose();
        _jcLocationHttpClient.Dispose();
        HttpClient.Dispose();
    }
}
