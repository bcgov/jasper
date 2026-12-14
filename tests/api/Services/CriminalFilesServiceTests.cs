using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using MapsterMapper;
using Moq;
using Scv.Api.Services.Files;
using Scv.Core.Exceptions;
using Scv.Core.Helpers.Extensions;
using Scv.Models.Criminal.Appearances;
using Scv.Models.Criminal.Detail;
using Scv.Models.Search;
using tests.api.Fixtures;
using Xunit;

namespace tests.api.Services;

[Collection("ServiceFixture")]
public class CriminalFilesServiceTests(FilesServiceFixture filesServiceFixture)
{
    private const string PartId = "part-1";
    private readonly FilesServiceFixture _filesServiceFixture = filesServiceFixture;

    [Theory]
    [InlineData(CriminalFileDetailResponseCourtLevelCd.S)]
    [InlineData(CriminalFileDetailResponseCourtLevelCd.A)]
    public async Task FileOverviewAsync_ThrowsNotAuthorized_WhenFileIsProhibited(CriminalFileDetailResponseCourtLevelCd courtLevel)
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        SetupCriminalDetail(fileId, courtLevel);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.FileOverviewAsync(fileId));
    }

    [Fact]
    public async Task FileAppearancesAsync_ThrowsNotAuthorized_AndDoesNotRequestAppearances_WhenFileIsProhibited()
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        SetupCriminalDetail(fileId, CriminalFileDetailResponseCourtLevelCd.S);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.FileAppearancesAsync(fileId));

        _filesServiceFixture.MockFileServicesClient.Verify(
            c => c.FilesCriminalAppearancesAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<FutureYN?>(), It.IsAny<HistoryYN?>(), It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task FileHearingRestrictionsAsync_ThrowsNotAuthorized_OnCacheMissAndCacheHit()
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        SetupCriminalDetail(fileId, CriminalFileDetailResponseCourtLevelCd.A);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.FileHearingRestrictionsAsync(fileId));
        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.FileHearingRestrictionsAsync(fileId));

        _filesServiceFixture.MockFileServicesClient.Verify(
            c => c.FilesCriminalGetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), fileId),
            Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AppearanceDetailAsync_ThrowsNotAuthorized_WhenFileIsProhibited(bool appearanceLookupFails)
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        SetupCriminalDetail(fileId, CriminalFileDetailResponseCourtLevelCd.S);
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCriminalAppearancesAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<FutureYN?>(), It.IsAny<HistoryYN?>(), fileId))
            .Returns(appearanceLookupFails
                ? Task.FromException<CriminalFileAppearancesResponse>(new InvalidOperationException("Appearance lookup failed."))
                : Task.FromResult(new CriminalFileAppearancesResponse()));
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCriminalAppearanceCountsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new CriminalFileAppearanceCountResponse());
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCriminalAppearanceAppearancemethodsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new CriminalFileAppearanceApprMethodResponse());
        var mapper = new Mock<IMapper>(MockBehavior.Strict);
        mapper
            .Setup(m => m.Map<CriminalFileAppearances>(It.IsAny<CriminalFileAppearancesResponse>()))
            .Returns(new CriminalFileAppearances { ApprDetail = [] });
        var service = CreateService(mapper.Object);

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.AppearanceDetailAsync(fileId, "appr-1", PartId));

        mapper.Verify(m => m.Map<RedactedCriminalFileDetailResponse>(It.IsAny<object>()), Times.Never);
    }

    [Theory]
    [InlineData("S")]
    [InlineData("a")]
    public async Task AppearanceDetailDocuments_ThrowsNotAuthorized_WhenAccusedFileIsProhibited(string courtLevel)
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        SetupCriminalContent(fileId, courtLevel);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.AppearanceDetailDocuments(fileId, PartId));

        _filesServiceFixture.MockDocumentConverter.Verify(d => d.GetCriminalDocuments(It.IsAny<CfcAccusedFile>()), Times.Never);
    }

    [Theory]
    [InlineData("P")]
    [InlineData(null)]
    [InlineData("")]
    public async Task AppearanceDetailDocuments_ReturnsDocuments_WhenAccusedFileIsAllowed(string courtLevel)
    {
        _filesServiceFixture.Reset();
        var fileId = UniqueFileId();
        SetupCriminalContent(fileId, courtLevel);
        var documents = new List<CriminalDocument> { new() };
        _filesServiceFixture.MockDocumentConverter
            .Setup(d => d.GetCriminalDocuments(It.IsAny<CfcAccusedFile>()))
            .ReturnsAsync(documents);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        var result = await service.AppearanceDetailDocuments(fileId, PartId);

        Assert.Same(documents, result.Documents);
    }

    [Theory]
    [InlineData(CourtLevelCd.A, CourtClassCd.A)]
    [InlineData(CourtLevelCd.P, CourtClassCd.F)]
    public async Task RecordOfProceedingsAsync_UnsupportedSelection_PreservesUpstreamError(CourtLevelCd selector, CourtClassCd courtClass)
    {
        _filesServiceFixture.Reset();
        var failure = new InvalidOperationException("Unsupported report selection.");
        _filesServiceFixture.MockFileServicesClient.Setup(c => c.FilesRecordOfProceedingsAsync(
            _filesServiceFixture.Principal.AgencyCode(), _filesServiceFixture.Principal.ParticipantId(),
            "SCV", PartId, "2", selector, courtClass))
            .ThrowsAsync(failure);
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RecordOfProceedingsAsync(PartId, "2", selector, courtClass));

        Assert.Same(failure, error);
    }

    [Fact]
    public async Task RecordOfProceedingsAsync_ServiceCallerWithoutClaims_UsesConfiguredCredentials()
    {
        using var fixture = new FilesServiceFixture();
        fixture.WithClaims();
        var config = fixture.MockConfiguration.Object;
        var report = new RopResponse();
        fixture.MockFileServicesClient.Setup(c => c.FilesRecordOfProceedingsAsync(
            config.GetSection("Request:AgencyIdentifierId").Value, config.GetSection("Request:PartId").Value,
            "SCV", PartId, "2", CourtLevelCd.P, CourtClassCd.A)).ReturnsAsync(report);

        Assert.Same(report, await fixture.MockFilesService.Object.Criminal.RecordOfProceedingsAsync(
            PartId, "2", CourtLevelCd.P, CourtClassCd.A));
    }

    [Fact]
    public async Task SearchAsync_ExcludesSupremeAndAppealRows()
    {
        _filesServiceFixture.Reset();
        SetupCriminalSearch(new FileSearchResponse
        {
            ResponseCd = "0",
            RecCount = "3",
            FileDetail =
            [
                new FileDetail { MdocJustinNo = "p", CourtLevelCd = CourtLevelCd.P },
                new FileDetail { MdocJustinNo = "s", CourtLevelCd = CourtLevelCd.S },
                new FileDetail { MdocJustinNo = "a", CourtLevelCd = CourtLevelCd.A },
            ]
        });
        var service = CreateService(new Mock<IMapper>(MockBehavior.Strict).Object);

        var result = await service.SearchAsync(new FilesCriminalQuery { SearchMode = SearchMode.FILENO });

        Assert.Equal("p", Assert.Single(result.FileDetail).MdocJustinNo);
        Assert.Equal("3", result.RecCount);
    }

    [Fact]
    public async Task GetFilesByAgencyIdCodeAndFileNumberText_ExcludesProhibitedFileDetails_OnMultipleMatches()
    {
        _filesServiceFixture.Reset();
        var allowedFileId = UniqueFileId();
        var prohibitedFileId = UniqueFileId();
        SetupCriminalSearch(new FileSearchResponse
        {
            ResponseCd = "0",
            FileDetail =
            [
                new FileDetail { MdocJustinNo = allowedFileId, CourtLevelCd = CourtLevelCd.P },
                new FileDetail { MdocJustinNo = prohibitedFileId, CourtLevelCd = CourtLevelCd.P },
            ]
        });
        SetupCriminalDetail(allowedFileId, CriminalFileDetailResponseCourtLevelCd.P);
        SetupCriminalDetail(prohibitedFileId, CriminalFileDetailResponseCourtLevelCd.A);
        var mapper = new Mock<IMapper>(MockBehavior.Strict);
        mapper
            .Setup(m => m.Map<RedactedCriminalFileDetailResponse>(It.IsAny<CriminalFileDetailResponse>()))
            .Returns((object source) => new RedactedCriminalFileDetailResponse
            {
                JustinNo = ((CriminalFileDetailResponse)source).JustinNo
            });
        var service = CreateService(mapper.Object);

        var result = await service.GetFilesByAgencyIdCodeAndFileNumberText("loc", "123", CourtLevelCd.P);

        Assert.Equal(allowedFileId, Assert.Single(result).JustinNo);
    }

    private static string UniqueFileId() => Guid.NewGuid().ToString("N");

    private void SetupCriminalDetail(string fileId, CriminalFileDetailResponseCourtLevelCd courtLevel)
    {
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCriminalGetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), fileId))
            .ReturnsAsync(new CriminalFileDetailResponse { JustinNo = fileId, CourtLevelCd = courtLevel });
    }

    private void SetupCriminalContent(string fileId, string courtLevel)
    {
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCriminalFilecontentAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                fileId))
            .ReturnsAsync(new CriminalFileContent
            {
                AccusedFile = [new CfcAccusedFile { MdocJustinNo = fileId, PartId = PartId, CourtLevelCd = courtLevel }]
            });
    }

    private void SetupCriminalSearch(FileSearchResponse response)
    {
        _filesServiceFixture.MockFileServicesClient
            .Setup(c => c.FilesCriminalGetAsync(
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

    private CriminalFilesService CreateService(IMapper mapper)
    {
        return new CriminalFilesService(
            _filesServiceFixture.MockConfiguration.Object,
            _filesServiceFixture.MockFileServicesClient.Object,
            mapper,
            _filesServiceFixture.MockLookupService.Object,
            _filesServiceFixture.MockLocationService.Object,
            _filesServiceFixture.Cache,
            _filesServiceFixture.Principal,
            _filesServiceFixture.MockDocumentConverter.Object,
            _filesServiceFixture.MockPCSSFileDetailClient.Object);
    }
}
