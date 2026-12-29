using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using Microsoft.AspNetCore.WebUtilities;
using Moq;
using Scv.Api.Documents.Strategies;
using Scv.Core.Exceptions;
using Scv.Core.Helpers.Extensions;
using Scv.Models.Document;
using tests.api.Fixtures;
using Xunit;

namespace tests.api.Documents.Strategies;

public class FileStrategyTest : IDisposable
{
    private const string FileId = "file-id";
    private const string DocumentId = "reference+key/with=characters";
    private const string CorrelationId = "correlation-id";
    private static readonly byte[] Content = "Hello, world!"u8.ToArray();
    private readonly FilesServiceFixture _fixture = new();

    [Fact]
    public async Task Invoke_ReturnsMemoryStreamWithDocumentContent()
    {
        SetupCivilDetail(CivilFileDetailResponseCourtLevelCd.P);
        SetupDocument(CorrelationId, new FileResponse(200, null, new MemoryStream(Content), null, null));

        var strategy = new FileStrategy(() => _fixture.MockFilesService.Object);
        using var result = await strategy.Invoke(CreateRequest(CorrelationId));

        Assert.NotNull(result);
        Assert.Equal(0, result.Position);
        Assert.Equal(Content, result.ToArray());
    }

    [Fact]
    public async Task Invoke_RewindsSourceStreamBeforeCopying()
    {
        SetupCivilDetail(CivilFileDetailResponseCourtLevelCd.P);
        var source = new MemoryStream(Content) { Position = Content.Length };
        SetupDocument(CorrelationId, new FileResponse(200, null, source, null, null));

        var strategy = new FileStrategy(() => _fixture.MockFilesService.Object);
        using var result = await strategy.Invoke(CreateRequest(CorrelationId));

        Assert.NotNull(result);
        Assert.Equal(Content, result.ToArray());
        Assert.False(source.CanRead);
    }

    [Fact]
    public void Type_ReturnsFile()
    {
        var strategy = new FileStrategy(() => _fixture.MockFilesService.Object);

        Assert.Equal(DocumentType.File, strategy.Type);
    }

    [Fact]
    public async Task Invoke_CriminalFileWithNoCorrelationId_GeneratesAndForwardsIt()
    {
        var agencyCode = _fixture.Principal.AgencyCode();
        var participantId = _fixture.Principal.ParticipantId();
        var request = CreateRequest();
        request.IsCriminal = true;
        _fixture.MockFileServicesClient.Setup(client => client.FilesCriminalGetAsync(agencyCode, participantId, "SCV", FileId))
            .ReturnsAsync(new CriminalFileDetailResponse { JustinNo = FileId });
        _fixture.MockFileServicesClient.Setup(client => client.FilesCriminalFilecontentAsync(
            agencyCode, participantId, "SCV", null, null, null, null, FileId))
            .ReturnsAsync(new CriminalFileContent
            {
                AccusedFile = [new CfcAccusedFile { MdocJustinNo = FileId, Document = [new CfcDocument { ImageId = DocumentId }] }]
            });
        _fixture.MockFileServicesClient.Setup(client => client.FilesDocumentAsync(
            agencyCode, participantId, "SCV", DocumentId, "R", FileId, true, It.IsAny<string>()))
            .ReturnsAsync(new FileResponse(200, null, new MemoryStream([1]), null, null));

        using var result = await new FileStrategy(() => _fixture.MockFilesService.Object).Invoke(request);

        Assert.True(Guid.TryParse(request.CorrelationId, out _));
        _fixture.MockFileServicesClient.Verify(client => client.FilesDocumentAsync(
            agencyCode, participantId, "SCV", DocumentId, "R", FileId, true, request.CorrelationId), Times.Once);
    }

    [Theory]
    [InlineData(CivilFileDetailResponseCourtLevelCd.S)]
    [InlineData(CivilFileDetailResponseCourtLevelCd.A)]
    public async Task Invoke_ProhibitedFile_PropagatesSameDenialAsDirectRetrieval(CivilFileDetailResponseCourtLevelCd courtLevel)
    {
        SetupCivilDetail(courtLevel);
        var service = _fixture.MockFilesService.Object;

        var directDenial = await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => service.DocumentAsync(DocumentId, false, FileId));
        var strategyDenial = await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => new FileStrategy(() => service).Invoke(CreateRequest()));

        Assert.Equal(directDenial.Message, strategyDenial.Message);
        _fixture.MockFileServicesClient.Verify(client => client.FilesCivilGetAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV", FileId), Times.Once);
        _fixture.MockFileServicesClient.Verify(client => client.FilesDocumentAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<bool?>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Invoke_MissingUserClaims_FailsBeforeRequestingMetadataOrBytes()
    {
        _fixture.WithClaims();

        var error = await Assert.ThrowsAsync<ArgumentNullException>(
            () => new FileStrategy(() => _fixture.MockFilesService.Object).Invoke(CreateRequest()));

        Assert.Equal("requestAgencyIdentifierId", error.ParamName);
    }

    private void SetupCivilDetail(CivilFileDetailResponseCourtLevelCd courtLevel) =>
        _fixture.MockFileServicesClient.Setup(client => client.FilesCivilGetAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV", FileId))
            .ReturnsAsync(new CivilFileDetailResponse
            {
                PhysicalFileId = FileId,
                CourtLevelCd = courtLevel,
                ReferenceDocument = [new CvfcRefDocument3 { ObjectGuid = DocumentId }]
            });

    private void SetupDocument(string correlationId, FileResponse response) =>
        _fixture.MockFileServicesClient.Setup(client => client.FilesDocumentAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV",
            DocumentId, "I", FileId, true, correlationId)).ReturnsAsync(response);

    private static PdfDocumentRequestDetails CreateRequest(string correlationId = null) => new()
    {
        DocumentId = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(DocumentId)),
        FileId = FileId,
        CorrelationId = correlationId
    };

    public void Dispose() => _fixture.Dispose();
}
