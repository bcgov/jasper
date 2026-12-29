using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Scv.Api.Constants;
using Scv.Api.Controllers;
using Scv.Api.Documents;
using Scv.Api.Services.Files;
using Scv.Core.Exceptions;
using Scv.Core.Helpers.Extensions;
using Scv.Models.Archive;
using tests.api.Fixtures;
using Xunit;

namespace tests.api.Controllers;

public class FilesDocumentAuthorizationTests : IDisposable
{
    private readonly FilesServiceFixture _fixture = new();

    [Fact]
    public async Task GetDocumentAndGetArchive_ProhibitedOrdinaryDocument_PropagatesDenialWithoutPartialOutput()
    {
        const string provincialFileId = "100";
        const string prohibitedFileId = "200";
        const string provincialDocumentId = "300";
        const string prohibitedDocumentId = "400";
        var agency = _fixture.Principal.AgencyCode();
        var participant = _fixture.Principal.ParticipantId();
        _fixture.MockFileServicesClient.Setup(client => client.FilesCivilGetAsync(agency, participant, "SCV", provincialFileId))
            .ReturnsAsync(new CivilFileDetailResponse
            {
                PhysicalFileId = provincialFileId,
                Document = [new CvfcDocument3 { CivilDocumentId = provincialDocumentId }]
            });
        _fixture.MockFileServicesClient.Setup(client => client.FilesCivilGetAsync(agency, participant, "SCV", prohibitedFileId))
            .ReturnsAsync(new CivilFileDetailResponse
            {
                PhysicalFileId = prohibitedFileId,
                CourtLevelCd = CivilFileDetailResponseCourtLevelCd.A,
                Document = [new CvfcDocument3 { CivilDocumentId = prohibitedDocumentId }]
            });
        var source = new MemoryStream([1]);
        _fixture.MockFileServicesClient.Setup(client => client.FilesDocumentAsync(
            agency, participant, "SCV", provincialDocumentId, "I", provincialFileId, true, It.IsAny<string>()))
            .ReturnsAsync(new FileResponse(200, null, source, null, null));

        var controller = CreateController(out var httpContext);
        var encodedProhibitedId = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(prohibitedDocumentId));
        var archive = new ArchiveRequest
        {
            ZipName = "documents.zip",
            DocumentRequests =
            [
                new() { FileId = provincialFileId, Base64UrlEncodedDocumentId = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(provincialDocumentId)) },
                new() { FileId = prohibitedFileId, Base64UrlEncodedDocumentId = encodedProhibitedId }
            ]
        };

        var directDenial = await Assert.ThrowsAnyAsync<NotAuthorizedException>(
            () => controller.GetDocument(encodedProhibitedId, "document.pdf", false, prohibitedFileId, "correlation-id"));
        var archiveDenial = await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => controller.GetArchive(archive));

        Assert.Equal(CourtFileAccess.DeniedMessage, directDenial.Message);
        Assert.Equal(directDenial.Message, archiveDenial.Message);
        Assert.False(httpContext.Response.HasStarted);
        Assert.False(source.CanRead);
        _fixture.MockFileServicesClient.Verify(client => client.FilesDocumentAsync(
            agency, participant, "SCV", prohibitedDocumentId, "I", prohibitedFileId, It.IsAny<bool?>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task GetCivilCourtSummaryReportAndGetArchive_NonVc_IgnoreVcParentAndComposeMultipleFiles()
    {
        const string fileId = "100";
        const string appearanceId = "12345";
        const string otherFileId = "200";
        const string otherAppearanceId = "67890";
        const string irrelevantVcFileId = "999";
        var agency = _fixture.Principal.AgencyCode();
        var participant = _fixture.Principal.ParticipantId();
        var content = "%PDF-report"u8.ToArray();
        var encoded = Convert.ToBase64String(content);
        _fixture.MockFileServicesClient.Setup(c => c.FilesCivilGetAsync(agency, participant, "SCV", irrelevantVcFileId))
            .ReturnsAsync(new CivilFileDetailResponse
            {
                PhysicalFileId = irrelevantVcFileId,
                CourtLevelCd = CivilFileDetailResponseCourtLevelCd.S
            });
        _fixture.MockFileServicesClient.Setup(c => c.FilesCivilFilecontentAsync(
            agency, participant, "SCV", null, null, null, appearanceId, null))
            .ReturnsAsync(new CivilFileContent
            {
                CivilFile = [new CvfcCivilFile { PhysicalFileID = fileId, CourtLevelCd = "P" }]
            });
        _fixture.MockFileServicesClient.Setup(c => c.FilesCivilFilecontentAsync(
            agency, participant, "SCV", null, null, null, otherAppearanceId, null))
            .ReturnsAsync(new CivilFileContent
            {
                CivilFile = [new CvfcCivilFile { PhysicalFileID = otherFileId, CourtLevelCd = "P" }]
            });
        _fixture.MockFileServicesClient.Setup(c => c.FilesCivilCourtsummaryreportAsync(agency, participant, "SCV", appearanceId, JustinReportName.CEISR035))
            .ReturnsAsync(new JustinReportResponse { ResponseCd = "0", ReportContent = encoded });
        _fixture.MockFileServicesClient.Setup(c => c.FilesCivilCourtsummaryreportAsync(agency, participant, "SCV", otherAppearanceId, JustinReportName.CEISR035))
            .ReturnsAsync(new JustinReportResponse { ResponseCd = "0", ReportContent = encoded });
        // The existing archive accepts this fixture code for ZIP composition. The upstream success code is unspecified here.
        _fixture.MockFileServicesClient.Setup(c => c.FilesRecordOfProceedingsAsync(agency, participant, "SCV", "part-1", "2", CourtLevelCd.P, CourtClassCd.T))
            .ReturnsAsync(new RopResponse { ResultCd = "1", B64Content = encoded });
        var controller = CreateController(out _);
        var request = new ArchiveRequest
        {
            ZipName = "reports",
            VcCivilFileId = irrelevantVcFileId,
            CsrRequests =
            [
                new() { AppearanceId = appearanceId, PdfFileName = "csr" },
                new() { AppearanceId = otherAppearanceId, PdfFileName = "other-csr" }
            ],
            RopRequests = [new() { PartId = "part-1", ProfSequenceNumber = "2", CourtLevelCode = CourtLevelCd.P, CourtClassCode = CourtClassCd.T, PdfFileName = "rop" }]
        };

        var csr = Assert.IsType<FileContentResult>(await controller.GetCivilCourtSummaryReport(appearanceId, "csr.pdf", irrelevantVcFileId));
        var rop = Assert.IsType<FileContentResult>(await controller.GetRecordsOfProceeding("part-1", "rop.pdf", "2", CourtLevelCd.P, CourtClassCd.T));
        var archive = Assert.IsType<FileContentResult>(await controller.GetArchive(request));

        Assert.Equal(content, csr.FileContents);
        Assert.Equal(content, rop.FileContents);
        using var zip = new ZipArchive(new MemoryStream(archive.FileContents));
        Assert.Equal(new[] { "csr.pdf", "other-csr.pdf", "rop.pdf" }, zip.Entries.Select(entry => entry.Name));
        _fixture.MockFileServicesClient.Verify(c => c.FilesCivilGetAsync(agency, participant, "SCV", irrelevantVcFileId), Times.Never);
        _fixture.MockFileServicesClient.Verify(c => c.FilesCivilFilecontentAsync(
            agency, participant, "SCV", null, null, null, appearanceId, null), Times.AtLeastOnce);
        _fixture.MockFileServicesClient.Verify(c => c.FilesCivilFilecontentAsync(
            agency, participant, "SCV", null, null, null, otherAppearanceId, null), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetArchive_MixedReportFailures_PreservesConfirmedDenial(bool denyCsr)
    {
        const string appearanceId = "12345";
        var agency = _fixture.Principal.AgencyCode();
        var participant = _fixture.Principal.ParticipantId();
        var selector = denyCsr ? CourtLevelCd.P : CourtLevelCd.S;
        _fixture.MockFileServicesClient.Setup(c => c.FilesCivilFilecontentAsync(
            agency, participant, "SCV", null, null, null, appearanceId, null))
            .ReturnsAsync(new CivilFileContent
            {
                CivilFile = denyCsr ? [new CvfcCivilFile { PhysicalFileID = "100", CourtLevelCd = "S" }] : []
            });
        if (denyCsr)
        {
            _fixture.MockFileServicesClient.Setup(c => c.FilesRecordOfProceedingsAsync(
                agency, participant, "SCV", "part-1", "2", selector, CourtClassCd.A))
                .Returns(Task.FromCanceled<RopResponse>(new CancellationToken(canceled: true)));
        }
        var controller = CreateController(out var context);
        var request = new ArchiveRequest
        {
            ZipName = "reports",
            CsrRequests = [new() { AppearanceId = appearanceId, PdfFileName = "csr" }],
            RopRequests = [new() { PartId = "part-1", ProfSequenceNumber = "2", CourtLevelCode = selector, CourtClassCode = CourtClassCd.A, PdfFileName = "rop" }]
        };

        await Assert.ThrowsAsync<CourtFileDeniedException>(() => denyCsr
            ? controller.GetCivilCourtSummaryReport(appearanceId, "csr.pdf")
            : controller.GetRecordsOfProceeding("part-1", "rop.pdf", "2", selector, CourtClassCd.A));
        await Assert.ThrowsAsync<CourtFileDeniedException>(() => controller.GetArchive(request));

        Assert.False(context.Response.HasStarted);
    }

    [Fact]
    public async Task GetArchive_StartsRopsBeforeCsrs_AndDoesNotStartDocumentsWhenCsrLookupFails()
    {
        const string appearanceId = "12345";
        const string documentFileId = "200";
        var agency = _fixture.Principal.AgencyCode();
        var participant = _fixture.Principal.ParticipantId();
        _fixture.MockFileServicesClient.Setup(c => c.FilesRecordOfProceedingsAsync(
            agency, participant, "SCV", "part-1", "2", CourtLevelCd.P, CourtClassCd.A))
            .ReturnsAsync(new RopResponse());
        var association = new TaskCompletionSource<CivilFileContent>();
        _fixture.MockFileServicesClient.Setup(c => c.FilesCivilFilecontentAsync(
            agency, participant, "SCV", null, null, null, appearanceId, null))
            .Callback(() => _fixture.MockFileServicesClient.Verify(c => c.FilesRecordOfProceedingsAsync(
                agency, participant, "SCV", "part-1", "2", CourtLevelCd.P, CourtClassCd.A), Times.Once))
            .Returns(association.Task);
        var controller = CreateController(out _);
        var request = new ArchiveRequest
        {
            ZipName = "archive.zip",
            CsrRequests = [new() { AppearanceId = appearanceId }],
            DocumentRequests = [new() { FileId = documentFileId, Base64UrlEncodedDocumentId = "MzAw" }],
            RopRequests = [new() { PartId = "part-1", ProfSequenceNumber = "2", CourtLevelCode = CourtLevelCd.P, CourtClassCode = CourtClassCd.A }]
        };

        var archive = controller.GetArchive(request);
        _fixture.MockFileServicesClient.Verify(c => c.FilesCivilGetAsync(agency, participant, "SCV", documentFileId), Times.Never);
        association.SetResult(new CivilFileContent { CivilFile = [] });

        await Assert.ThrowsAsync<NotFoundException>(() => archive);
        _fixture.MockFileServicesClient.Verify(c => c.FilesCivilGetAsync(agency, participant, "SCV", documentFileId), Times.Never);
    }

    private FilesController CreateController(out DefaultHttpContext context)
    {
        _fixture.MockConfiguration.Setup(config => config.GetSection("MaximumArchiveDocumentCount"))
            .Returns(Mock.Of<IConfigurationSection>(section => section.Value == "10"));
        context = new DefaultHttpContext { User = _fixture.Principal };
        return new FilesController(
            _fixture.MockConfiguration.Object, NullLogger<FilesController>.Instance, Mock.Of<IDocumentMerger>(),
            _fixture.MockFilesService.Object, null, new HttpContextAccessor { HttpContext = context })
        {
            ControllerContext = new ControllerContext { HttpContext = context }
        };
    }

    public void Dispose() => _fixture.Dispose();
}
