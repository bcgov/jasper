using System;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using Moq;
using Scv.Api.Constants;
using Scv.Api.Documents.Strategies;
using Scv.Api.Services.Files;
using Scv.Core.Helpers.Extensions;
using Scv.Models.Document;
using tests.api.Fixtures;
using Xunit;

namespace tests.api.Documents.Strategies;

public class CourtSummaryReportStrategyTest : IDisposable
{
    private const string AppearanceId = "12345";
    private const string FileId = "67890";
    private readonly FilesServiceFixture _fixture = new();

    [Fact]
    public async Task Invoke_ReturnsMemoryStreamWithDocumentContent()
    {
        var agency = _fixture.Principal.AgencyCode();
        var participant = _fixture.Principal.ParticipantId();
        var content = "%PDF-fake pdf content"u8.ToArray();
        _fixture.MockFileServicesClient.Setup(c => c.FilesCivilGetAsync(agency, participant, "SCV", FileId))
            .ReturnsAsync(new CivilFileDetailResponse
            {
                PhysicalFileId = FileId,
                Appearance = [new CvfcAppearance { AppearanceId = AppearanceId }]
            });
        _fixture.MockFileServicesClient.Setup(c => c.FilesCivilCourtsummaryreportAsync(
            agency, participant, "SCV", AppearanceId, JustinReportName.CEISR035))
            .ReturnsAsync(new JustinReportResponse { ReportContent = Convert.ToBase64String(content) });

        var documentRequest = new PdfDocumentRequestDetails { AppearanceId = AppearanceId, FileId = FileId };
        var strategy = CreateStrategy();
        using var resultStream = await strategy.Invoke(documentRequest);

        Assert.NotNull(resultStream);
        Assert.Equal(content, resultStream.ToArray());
    }

    [Fact]
    public async Task Invoke_ProhibitedFile_DeniesBeforeRetrievingReport()
    {
        _fixture.MockFileServicesClient.Setup(c => c.FilesCivilGetAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV", FileId))
            .ReturnsAsync(new CivilFileDetailResponse { PhysicalFileId = FileId, CourtLevelCd = CivilFileDetailResponseCourtLevelCd.A });

        await Assert.ThrowsAsync<CourtFileDeniedException>(() =>
            CreateStrategy().Invoke(new PdfDocumentRequestDetails { AppearanceId = AppearanceId, FileId = FileId }));
    }

    [Fact]
    public async Task Invoke_MissingCallerCredentials_RejectsBeforeAssociationLookup()
    {
        _fixture.WithClaims();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            CreateStrategy().Invoke(new PdfDocumentRequestDetails { AppearanceId = AppearanceId }));
    }

    [Fact]
    public void Type_ReturnsCourtSummary()
    {
        var strategy = CreateStrategy();

        var type = strategy.Type;

        Assert.Equal(DocumentType.CourtSummary, type);
    }

    private CourtSummaryReportStrategy CreateStrategy() => new(() => _fixture.MockFilesService.Object);

    public void Dispose() => _fixture.Dispose();
}
