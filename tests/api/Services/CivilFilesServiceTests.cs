using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using JCCommon.Clients.LookupCodeServices;
using LazyCache;
using LazyCache.Providers;
using MapsterMapper;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using Moq.Protected;
using Scv.Api.Constants;
using Scv.Api.Services;
using Scv.Api.Services.Files;
using Scv.Core.Exceptions;
using Scv.Core.Helpers;
using Scv.Core.Helpers.Extensions;
using Scv.Models.Civil.Detail;
using Scv.Models.Search;
using tests.api.Fixtures;
using Xunit;
using DetailedCivilAppearanceMethod = Scv.Models.Civil.AppearanceDetail.CivilAppearanceMethod;

namespace tests.api.Services;

[Collection("ServiceFixture")]
public class CivilFilesServiceTests(FilesServiceFixture filesServiceFixture)
{
    private const string FileId = "2506";
    private readonly FilesServiceFixture _filesServiceFixture = filesServiceFixture;

    [Fact]
    public async Task GetDocumentsByIds_Should_ReturnEmpty_When_FileIdOrDocumentIdsAreInvalid()
    {
        // Arrange
        _filesServiceFixture.Reset();
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        // Act
        var resultWithMissingFileId = await service.GetDocumentsByIds("", ["doc-1"]);
        var resultWithMissingDocumentIds = await service.GetDocumentsByIds(FileId, []);

        // Assert
        Assert.Empty(resultWithMissingFileId);
        Assert.Empty(resultWithMissingDocumentIds);

        _filesServiceFixture.MockFileServicesClient.Verify(
            s => s.FilesCivilGetAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task GetDocumentsByIds_Should_DedupeOtherDocs_ByCivilDocumentId()
    {
        // Arrange
        _filesServiceFixture.Reset();

        var mappedDetail = new RedactedCivilFileDetailResponse
        {
            Document =
            [
                new CivilDocument
                {
                    CivilDocumentId = "doc-1",
                    ImageId = "img-1",
                    DocumentTypeCd = "AFF",
                    Issue = []
                },
                new CivilDocument
                {
                    CivilDocumentId = "doc-1",
                    ImageId = "img-2",
                    DocumentTypeCd = "AFF",
                    Issue = []
                },
                new CivilDocument
                {
                    CivilDocumentId = "doc-2",
                    ImageId = "img-3",
                    DocumentTypeCd = "AFF",
                    Issue = []
                }
            ],
            ReferenceDocument = []
        };

        var mapper = new Mock<IMapper>(MockBehavior.Strict);
        mapper
            .Setup(m => m.Map<RedactedCivilFileDetailResponse>(It.IsAny<CivilFileDetailResponse>()))
            .Returns(mappedDetail);

        _filesServiceFixture.MockFileServicesClient
            .Setup(s => s.FilesCivilGetAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                FileId))
            .ReturnsAsync(new CivilFileDetailResponse
            {
                Appearance = [],
                Document = [],
                ReferenceDocument = []
            });

        _filesServiceFixture.MockFileServicesClient
            .Setup(s => s.FilesCivilFilecontentAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                FileId))
            .ReturnsAsync(new CivilFileContent
            {
                CivilFile =
                [
                    new CvfcCivilFile
                    {
                        PhysicalFileID = FileId,
                        Document = []
                    }
                ]
            });

        _filesServiceFixture.MockLookupService
            .Setup(s => s.GetDocumentCategory(It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync("AFFIDAVITS");

        _filesServiceFixture.MockLookupService
            .Setup(s => s.GetDocumentDescriptionAsync(It.IsAny<string>()))
            .ReturnsAsync("Affidavit");

        var service = CreateService(mapper.Object);

        // Act
        var result = await service.GetDocumentsByIds(FileId, ["doc-1", "doc-2"]);

        // Assert
        Assert.Equal(2, result.Count);
        Assert.Single(result, d => d.CivilDocumentId == "doc-1");
        Assert.Single(result, d => d.CivilDocumentId == "doc-2");

        _filesServiceFixture.MockLookupService.Verify(
            s => s.GetDocumentCategory(It.IsAny<string>(), It.IsAny<string>()),
            Times.Exactly(2));
        _filesServiceFixture.MockLookupService.Verify(
            s => s.GetDocumentDescriptionAsync(It.IsAny<string>()),
            Times.Exactly(2));
    }

    #region Court Level Authorization

    [Theory]
    [InlineData(CivilFileDetailResponseCourtLevelCd.S, true)]
    [InlineData(CivilFileDetailResponseCourtLevelCd.A, true)]
    [InlineData(CivilFileDetailResponseCourtLevelCd.S, false)]
    [InlineData(CivilFileDetailResponseCourtLevelCd.A, false)]
    public async Task FileIdAsync_ThrowsNotAuthorized_ForProhibitedCourtLevel_RegardlessOfUser(
        CivilFileDetailResponseCourtLevelCd courtLevel, bool isSupremeUser)
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        SetupCivilDetail(fileId, courtLevel);
        SetupCivilContent(fileId);
        SetupCivilAppearances(fileId);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object, CreatePrincipal(isSupremeUser));

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.FileIdAsync(fileId, false, false));
    }

    [Fact]
    public async Task DetailedAppearanceDocuments_ThrowsNotAuthorized_OnCacheMissAndCacheHit()
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        SetupCivilDetail(fileId, CivilFileDetailResponseCourtLevelCd.S);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.DetailedAppearanceDocuments(fileId, "appr-1"));
        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.DetailedAppearanceDocuments(fileId, "appr-1"));

        _filesServiceFixture.MockFileServicesClient.Verify(
            c => c.FilesCivilGetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), fileId),
            Times.Once);
    }

    [Fact]
    public async Task DetailedAppearanceParties_ThrowsNotAuthorized_WhenFileIsProhibited()
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        SetupCivilDetail(fileId, CivilFileDetailResponseCourtLevelCd.A);
        SetupCivilAppearances(fileId);
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCivilAppearancePartiesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new CivilFileAppearancePartyResponse { Party = [] });
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.DetailedAppearanceParties(fileId, "appr-1"));
    }

    [Fact]
    public async Task DetailedAppearanceMethods_ThrowsNotAuthorized_AndDoesNotRequestMethods_WhenFileIsProhibited()
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        SetupCivilDetail(fileId, CivilFileDetailResponseCourtLevelCd.S);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.DetailedAppearanceMethods(fileId, "appr-1"));
        await Assert.ThrowsAsync<CourtFileDeniedException>(() =>
            service.CourtSummaryReportAsync("appr-1", JustinReportName.CEISR035, fileId));

        _filesServiceFixture.MockFileServicesClient.Verify(
            c => c.FilesCivilAppearanceAppearancemethodsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
        _filesServiceFixture.MockFileServicesClient.Verify(
            c => c.FilesCivilCourtsummaryreportAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DetailedAppearanceMethods_WhenParentIsMissing_IgnoresMatchingAppearanceResponse(bool hasFileDetailResponse)
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        const string appearanceId = "appr-1";
        SetupCivilDetail(fileId, hasFileDetailResponse ? new CivilFileDetailResponse() : null);
        SetupCivilAppearances(fileId, new CivilFileAppearancesResponse
        {
            ApprDetail = [new CivilAppearanceDetail { AppearanceId = appearanceId }]
        });
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        var result = await service.DetailedAppearanceMethods(fileId, appearanceId);

        Assert.Null(result);
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.CourtSummaryReportAsync(appearanceId, JustinReportName.CEISR035, fileId));
        _filesServiceFixture.MockFileServicesClient.Verify(
            c => c.FilesCivilAppearancesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<FutureYN?>(), It.IsAny<HistoryYN?>(), fileId),
            Times.Never);
        _filesServiceFixture.MockFileServicesClient.Verify(
            c => c.FilesCivilAppearanceAppearancemethodsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DetailedAppearanceMethods_ValidProvincialAppearance_ReturnsMethodsWithoutAppearanceEnrichment(bool isInFileDetail)
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        const string appearanceId = "appr-1";
        SetupCivilDetail(fileId, CivilFileDetailResponseCourtLevelCd.P,
            new CvfcAppearance { AppearanceId = isInFileDetail ? appearanceId : "appr-previous" });
        if (!isInFileDetail)
        {
            _filesServiceFixture.MockFileServicesClient
                .Setup(c => c.FilesCivilAppearancesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), FutureYN.Y, HistoryYN.Y, fileId))
                .ReturnsAsync(new CivilFileAppearancesResponse
                {
                    ApprDetail =
                    [
                        new CivilAppearanceDetail
                        {
                            AppearanceId = appearanceId,
                            HistoryYN = CivilAppearanceDetailHistoryYN.N,
                            CourtAgencyId = "unknown-location"
                        }
                    ]
                });
        }

        const string methodCode = "VID";
        const string roleCode = "DEF";
        var methods = new CivilFileAppearanceApprMethodResponse
        {
            AppearanceMethod = [new CivilAppearanceMethod { AppearanceMethodCd = methodCode, RoleTypeCd = roleCode }]
        };
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCivilAppearanceAppearancemethodsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), appearanceId))
            .ReturnsAsync(methods);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var lookupCache = new CachingService(new Lazy<ICacheProvider>(() => new MemoryCacheProvider(memoryCache)));
        await lookupCache.GetOrAddAsync("CivilAssetsDescriptions", () =>
            Task.FromResult<ICollection<LookupCode>>([new LookupCode { Code = methodCode, LongDesc = "Video" }]));
        await lookupCache.GetOrAddAsync("Roles", () =>
            Task.FromResult<ICollection<LookupCode>>([new LookupCode { Code = roleCode, ShortDesc = "Defendant" }]));
        var mockHandler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        mockHandler.Protected().Setup("Dispose", args: [true]);
        using var httpClient = new HttpClient(mockHandler.Object);
        var lookupService = new LookupService(_filesServiceFixture.MockConfiguration.Object,
            new LookupCodeServicesClient(httpClient), lookupCache, Mock.Of<IDocumentCategoryService>());

        var mapper = new Mock<IMapper>(MockBehavior.Strict);
        mapper.Setup(m => m.Map<ICollection<DetailedCivilAppearanceMethod>>(methods.AppearanceMethod))
            .Returns([new DetailedCivilAppearanceMethod { AppearanceMethodCd = methodCode, RoleTypeCd = roleCode }]);
        var service = CreateService(mapper.Object, lookupService: lookupService);

        var result = await service.DetailedAppearanceMethods(fileId, appearanceId);
        var cachedResult = await service.DetailedAppearanceMethods(fileId, appearanceId);
        var report = new JustinReportResponse { ResponseCd = "0" };
        SetupCourtSummaryReport(appearanceId, report);

        Assert.Same(report, await service.CourtSummaryReportAsync(appearanceId, JustinReportName.CEISR035, fileId));
        Assert.Equal(appearanceId, result.AppearanceId);
        var method = Assert.Single(result.AppearanceMethod);
        Assert.Equal("Video", method.AppearanceMethodDesc);
        Assert.Equal("Defendant", method.RoleTypeDesc);
        Assert.Equal(methodCode, Assert.Single(cachedResult.AppearanceMethod).AppearanceMethodCd);
        _filesServiceFixture.MockFileServicesClient.Verify(
            c => c.FilesCivilAppearancesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<FutureYN?>(), It.IsAny<HistoryYN?>(), fileId),
            Times.Exactly(isInFileDetail ? 0 : 3));
        _filesServiceFixture.MockFileServicesClient.Verify(
            c => c.FilesCivilAppearanceAppearancemethodsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), appearanceId),
            Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DetailedAppearanceMethods_ReturnsNull_AndDoesNotRequestMethods_WhenAppearanceIsNotOnFile(bool hasAppearanceResponse)
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        SetupCivilDetail(fileId, CivilFileDetailResponseCourtLevelCd.P);
        SetupCivilAppearances(fileId, hasAppearanceResponse
            ? new CivilFileAppearancesResponse { ApprDetail = [new CivilAppearanceDetail { AppearanceId = "appr-on-file" }] }
            : null);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        var result = await service.DetailedAppearanceMethods(fileId, "appr-from-another-file");

        Assert.Null(result);
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.CourtSummaryReportAsync("appr-from-another-file", JustinReportName.CEISR035, fileId));
        _filesServiceFixture.MockFileServicesClient.Verify(
            c => c.FilesCivilAppearanceAppearancemethodsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Theory]
    [InlineData("12401", "P")]
    [InlineData("12402", null)]
    [InlineData("12403", "unrecognized")]
    public async Task CourtSummaryReportAsync_WithoutParent_RetrievesAppearanceAssociationForEachRequest(string appearanceId, string courtLevel)
    {
        _filesServiceFixture.Reset();
        var report = new JustinReportResponse { ResponseCd = "0" };
        SetupAppearanceAssociation(appearanceId, new CvfcCivilFile { PhysicalFileID = "100", CourtLevelCd = courtLevel });
        SetupCourtSummaryReport(appearanceId, report);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        Assert.Same(report, await service.CourtSummaryReportAsync(appearanceId, JustinReportName.CEISR035));
        Assert.Same(report, await service.CourtSummaryReportAsync(appearanceId, JustinReportName.CEISR035));
        _filesServiceFixture.MockFileServicesClient.Verify(c => c.FilesCivilFilecontentAsync(
            _filesServiceFixture.Principal.AgencyCode(), _filesServiceFixture.Principal.ParticipantId(),
            "SCV", null, null, null, appearanceId, null), Times.Exactly(2));
    }

    [Theory]
    [InlineData("12404", "S")]
    [InlineData("12405", "A")]
    public async Task CourtSummaryReportAsync_WithoutParent_DeniesWhenAnyAssociationIsProhibited(string appearanceId, string courtLevel)
    {
        _filesServiceFixture.Reset();
        SetupAppearanceAssociation(appearanceId,
            new CvfcCivilFile { PhysicalFileID = "100", CourtLevelCd = "P" },
            new CvfcCivilFile { PhysicalFileID = "200", CourtLevelCd = courtLevel });
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        await Assert.ThrowsAsync<CourtFileDeniedException>(() =>
            service.CourtSummaryReportAsync(appearanceId, JustinReportName.CEISR035));
        _filesServiceFixture.MockFileServicesClient.Verify(
            c => c.FilesCivilCourtsummaryreportAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Theory]
    [InlineData("12406", false)]
    [InlineData("12407", true)]
    public async Task CourtSummaryReportAsync_WithoutValidAssociation_ReportsMissingResource(string appearanceId, bool hasFileRow)
    {
        _filesServiceFixture.Reset();
        SetupAppearanceAssociation(appearanceId, hasFileRow ? [new CvfcCivilFile()] : []);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.CourtSummaryReportAsync(appearanceId, JustinReportName.CEISR035));
    }

    [Fact]
    public async Task GetDocumentsByIds_UsesSeparateBinderCachesAndDeniesProhibitedFile()
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        var agency = _filesServiceFixture.Principal.AgencyCode();
        _filesServiceFixture.Cache.Add($"CivilFileDetail-{fileId}-{agency}", new CivilFileDetailResponse
        {
            PhysicalFileId = fileId,
            CourtLevelCd = CivilFileDetailResponseCourtLevelCd.P
        });
        _filesServiceFixture.Cache.Add($"CivilFileContent-{fileId}-{agency}", new CivilFileContent());
        SetupCivilDetail(fileId, CivilFileDetailResponseCourtLevelCd.S);
        _filesServiceFixture.MockFileServicesClient.Setup(c => c.FilesCivilFilecontentAsync(
            agency, _filesServiceFixture.Principal.ParticipantId(), "SCV", null, null, null, null, fileId))
            .ReturnsAsync(new CivilFileContent());
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        await Assert.ThrowsAsync<CourtFileDeniedException>(() => service.GetDocumentsByIds(fileId, ["doc-1"]));
        await Assert.ThrowsAsync<CourtFileDeniedException>(() => service.GetDocumentsByIds(fileId, ["doc-1"]));

        _filesServiceFixture.MockFileServicesClient.Verify(client => client.FilesCivilGetAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), fileId), Times.Once);
        _filesServiceFixture.MockFileServicesClient.Verify(client => client.FilesCivilFilecontentAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), null, null, null, null, fileId), Times.Once);
    }

    [Fact]
    public async Task SearchAsync_ExcludesSupremeAndAppealRows()
    {
        _filesServiceFixture.Reset();
        SetupCivilSearch(new FileSearchResponse
        {
            ResponseCd = "0",
            RecCount = "3",
            FileDetail =
            [
                new FileDetail { PhysicalFileId = "p", CourtLevelCd = CourtLevelCd.P },
                new FileDetail { PhysicalFileId = "s", CourtLevelCd = CourtLevelCd.S },
                new FileDetail { PhysicalFileId = "a", CourtLevelCd = CourtLevelCd.A },
            ]
        });
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        var result = await service.SearchAsync(new FilesCivilQuery { SearchMode = SearchMode.FILENO });

        Assert.Equal("p", Assert.Single(result.FileDetail).PhysicalFileId);
        Assert.Equal("3", result.RecCount);
    }

    [Fact]
    public async Task GetFilesByAgencyIdCodeAndFileNumberText_ReturnsEmpty_WhenOnlyMatchIsProhibited()
    {
        _filesServiceFixture.Reset();
        SetupCivilSearch(new FileSearchResponse
        {
            ResponseCd = "0",
            FileDetail = [new FileDetail { PhysicalFileId = UniqueFileId(), CourtLevelCd = CourtLevelCd.S }]
        });
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        var result = await service.GetFilesByAgencyIdCodeAndFileNumberText("loc", "123", CourtLevelCd.P);

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetFilesByAgencyIdCodeAndFileNumberText_ExcludesProhibitedFileDetails_OnMultipleMatches()
    {
        _filesServiceFixture.Reset();
        var allowedFileId = UniqueFileId();
        var prohibitedFileId = UniqueFileId();
        SetupCivilSearch(new FileSearchResponse
        {
            ResponseCd = "0",
            FileDetail =
            [
                new FileDetail { PhysicalFileId = allowedFileId, CourtLevelCd = CourtLevelCd.P },
                new FileDetail { PhysicalFileId = prohibitedFileId, CourtLevelCd = CourtLevelCd.P },
            ]
        });
        SetupCivilDetail(allowedFileId, CivilFileDetailResponseCourtLevelCd.P);
        SetupCivilDetail(prohibitedFileId, CivilFileDetailResponseCourtLevelCd.S);
        var mapper = new Mock<IMapper>(MockBehavior.Strict);
        mapper
            .Setup(m => m.Map<RedactedCivilFileDetailResponse>(It.IsAny<CivilFileDetailResponse>()))
            .Returns((object source) => new RedactedCivilFileDetailResponse
            {
                PhysicalFileId = ((CivilFileDetailResponse)source).PhysicalFileId
            });
        var service = CreateService(mapper.Object);

        var result = await service.GetFilesByAgencyIdCodeAndFileNumberText("loc", "123", CourtLevelCd.P);

        Assert.Equal(allowedFileId, Assert.Single(result).PhysicalFileId);
    }

    #endregion Court Level Authorization

    private static string UniqueFileId() => Guid.NewGuid().ToString("N");

    private static ClaimsPrincipal CreatePrincipal(bool isSupremeUser)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(CustomClaimTypes.ApplicationCode, "SCV"),
            new Claim(CustomClaimTypes.JcParticipantId, "part-id"),
            new Claim(CustomClaimTypes.JcAgencyCode, "agency-code"),
            new Claim(CustomClaimTypes.IsSupremeUser, isSupremeUser.ToString()),
        ], "Cookies");
        return new ClaimsPrincipal(identity);
    }

    private void SetupCivilDetail(string fileId, CivilFileDetailResponseCourtLevelCd courtLevel, params CvfcAppearance[] appearances)
    {
        SetupCivilDetail(fileId, new CivilFileDetailResponse
        {
            PhysicalFileId = fileId,
            CourtLevelCd = courtLevel,
            Appearance = appearances,
            Document = [],
            ReferenceDocument = []
        });
    }

    private void SetupAppearanceAssociation(string appearanceId, params CvfcCivilFile[] files)
    {
        _filesServiceFixture.MockFileServicesClient.Setup(c => c.FilesCivilFilecontentAsync(
            _filesServiceFixture.Principal.AgencyCode(), _filesServiceFixture.Principal.ParticipantId(),
            "SCV", null, null, null, appearanceId, null))
            .ReturnsAsync(new CivilFileContent { CivilFile = files });
    }

    private void SetupCourtSummaryReport(string appearanceId, JustinReportResponse report)
    {
        _filesServiceFixture.MockFileServicesClient.Setup(c => c.FilesCivilCourtsummaryreportAsync(
            _filesServiceFixture.Principal.AgencyCode(), _filesServiceFixture.Principal.ParticipantId(),
            "SCV", appearanceId, JustinReportName.CEISR035))
            .ReturnsAsync(report);
    }

    private void SetupCivilDetail(string fileId, CivilFileDetailResponse response)
    {
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCivilGetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), fileId))
            .ReturnsAsync(response);
    }

    private void SetupCivilContent(string fileId)
    {
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCivilFilecontentAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                fileId))
            .ReturnsAsync((CivilFileContent)null);
    }

    private void SetupCivilAppearances(string fileId, CivilFileAppearancesResponse response = null)
    {
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCivilAppearancesAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<FutureYN?>(),
                It.IsAny<HistoryYN?>(),
                fileId))
            .ReturnsAsync(response);
    }

    private void SetupCivilSearch(FileSearchResponse response)
    {
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCivilGetAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<SearchMode>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CourtClassCd?>(),
                It.IsAny<CourtLevelCd?>(),
                It.IsAny<NameSearchTypeCd?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<SearchByCrownActiveOnlyYN?>(),
                It.IsAny<SearchByCrownFileDesignationCd?>(),
                It.IsAny<string>(),
                It.IsAny<string>()))
            .ReturnsAsync(response);
    }

    private CivilFilesService CreateService(IMapper mapper, ClaimsPrincipal principal = null, LookupService lookupService = null)
    {
        return new CivilFilesService(
            _filesServiceFixture.MockConfiguration.Object,
            _filesServiceFixture.MockFileServicesClient.Object,
            mapper,
            lookupService ?? _filesServiceFixture.MockLookupService.Object,
            _filesServiceFixture.MockLocationService.Object,
            _filesServiceFixture.Cache,
            principal ?? _filesServiceFixture.Principal,
            _filesServiceFixture.MockCivilLogger.Object,
            _filesServiceFixture.MockPCSSFileDetailClient.Object);
    }
}
