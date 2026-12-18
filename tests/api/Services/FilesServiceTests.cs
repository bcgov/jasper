using System;
using System.IO;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using Microsoft.Extensions.Configuration;
using Moq;
using Scv.Core.Exceptions;
using Scv.Core.Helpers.Extensions;
using tests.api.Fixtures;
using Xunit;

namespace tests.api.Services;

public class FilesServiceTests : IDisposable
{
    private const string FileId = "1234";
    private const string CivilDocumentId = "5678";
    private const string CivilImageId = "civil-image";
    private const string ReferenceGuid = "reference+key/with=characters";
    private const string CriminalImageId = "6196.0734";
    private const string CorrelationId = "correlation-id";
    private readonly FilesServiceFixture _fixture = new();

    [Theory]
    [InlineData(CivilDocumentId)]
    [InlineData(CivilImageId)]
    [InlineData(ReferenceGuid)]
    public async Task DocumentAsync_CivilDetailContainsDocument_ReturnsBytesWithoutFileContentLookup(string documentId)
    {
        SetupCivilDetail(new CivilFileDetailResponse
        {
            PhysicalFileId = FileId,
            CourtLevelCd = CivilFileDetailResponseCourtLevelCd.P,
            Document = [new CvfcDocument3 { CivilDocumentId = CivilDocumentId, ImageId = CivilImageId }],
            ReferenceDocument = [new CvfcRefDocument3 { ReferenceDocumentId = "reference-id", ObjectGuid = ReferenceGuid }]
        });
        using var expected = CreateResponse();
        _fixture.MockFileServicesClient.Setup(client => client.FilesDocumentAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV",
            documentId, "I", FileId, false, CorrelationId)).ReturnsAsync(expected);

        var result = await _fixture.MockFilesService.Object.DocumentAsync(documentId, false, FileId, CorrelationId, flatten: false);

        Assert.Same(expected, result);
    }

    [Theory]
    [InlineData(CivilDocumentId)]
    [InlineData(CivilImageId)]
    public async Task DocumentAsync_CivilDocumentOnlyInMatchedFileContent_ReturnsBytesWithOmittedCourtLevel(string documentId)
    {
        SetupCivilDetail(new CivilFileDetailResponse { PhysicalFileId = FileId });
        SetupCivilContent(new CvfcCivilFile
        {
            PhysicalFileID = FileId,
            Document = [new CvfcDocument { DocumentId = CivilDocumentId, ImageId = CivilImageId }]
        });
        using var expected = CreateResponse();
        _fixture.MockFileServicesClient.Setup(client => client.FilesDocumentAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV",
            documentId, "I", FileId, true, It.Is<string>(id => id != null && id.Length == 36)))
            .ReturnsAsync(expected);

        var result = await _fixture.MockFilesService.Object.DocumentAsync(documentId, false, FileId);

        Assert.Same(expected, result);
    }

    [Fact]
    public async Task DocumentAsync_CallerWithoutUserClaims_UsesConfiguredCredentialsForMetadataAndBytes()
    {
        const string agency = "configured-agency";
        const string participant = "configured-participant";
        _fixture.MockConfiguration.Setup(config => config.GetSection("Request:AgencyIdentifierId"))
            .Returns(Mock.Of<IConfigurationSection>(section => section.Value == agency));
        _fixture.MockConfiguration.Setup(config => config.GetSection("Request:PartId"))
            .Returns(Mock.Of<IConfigurationSection>(section => section.Value == participant));
        _fixture.WithClaims();
        _fixture.MockFileServicesClient.Setup(client => client.FilesCivilGetAsync(agency, participant, "SCV", FileId))
            .ReturnsAsync(new CivilFileDetailResponse
            {
                PhysicalFileId = FileId,
                Document = [new CvfcDocument3 { CivilDocumentId = CivilDocumentId }]
            });
        using var expected = CreateResponse();
        _fixture.MockFileServicesClient.Setup(client => client.FilesDocumentAsync(
            agency, participant, "SCV", CivilDocumentId, "I", FileId, true, CorrelationId)).ReturnsAsync(expected);

        var result = await _fixture.MockFilesService.Object.DocumentAsync(CivilDocumentId, false, FileId, CorrelationId);

        Assert.Same(expected, result);
    }

    [Theory]
    [InlineData(CivilDocumentId)]
    [InlineData(CivilImageId)]
    [InlineData("reference-id")]
    [InlineData("appearance-id")]
    public async Task DocumentAsync_UnverifiedCivilIdentifier_RejectsBeforeRequestingBytes(string documentId)
    {
        SetupCivilDetail(new CivilFileDetailResponse
        {
            PhysicalFileId = FileId,
            Document = [new CvfcDocument3 { CivilDocumentId = "other-doc", ImageId = "other-image" }],
            ReferenceDocument = [new CvfcRefDocument3 { ReferenceDocumentId = "reference-id", ObjectGuid = ReferenceGuid }],
            Appearance = [new CvfcAppearance { AppearanceId = "appearance-id" }]
        });
        SetupCivilContent(new CvfcCivilFile
        {
            PhysicalFileID = "unrelated-file",
            CourtLevelCd = "S",
            Document = [new CvfcDocument { DocumentId = CivilDocumentId, ImageId = CivilImageId }]
        });

        await Assert.ThrowsAsync<NotFoundException>(() => _fixture.MockFilesService.Object.DocumentAsync(documentId, false, FileId));

        VerifyNoBytesRequested();
    }

    [Theory]
    [InlineData(CivilFileDetailResponseCourtLevelCd.S)]
    [InlineData(CivilFileDetailResponseCourtLevelCd.A)]
    public async Task DocumentAsync_ProhibitedCivilFile_DeniesOnCacheMissAndHit(CivilFileDetailResponseCourtLevelCd courtLevel)
    {
        SetupCivilDetail(new CivilFileDetailResponse
        {
            PhysicalFileId = FileId,
            CourtLevelCd = courtLevel,
            Document = [new CvfcDocument3 { CivilDocumentId = CivilDocumentId }]
        });

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => _fixture.MockFilesService.Object.DocumentAsync(CivilDocumentId, false, FileId));
        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => _fixture.MockFilesService.Object.DocumentAsync(CivilDocumentId, false, FileId));

        _fixture.MockFileServicesClient.Verify(client => client.FilesCivilGetAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV", FileId), Times.Once);
        VerifyNoBytesRequested();
    }

    [Fact]
    public async Task DocumentAsync_ProhibitedCivilFileContentMatch_DeniesBeforeRequestingBytes()
    {
        SetupCivilDetail(new CivilFileDetailResponse { PhysicalFileId = FileId });
        SetupCivilContent(new CvfcCivilFile
        {
            PhysicalFileID = FileId,
            CourtLevelCd = "S",
            Document = [new CvfcDocument { DocumentId = CivilDocumentId }]
        });

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => _fixture.MockFilesService.Object.DocumentAsync(CivilDocumentId, false, FileId));

        VerifyNoBytesRequested();
    }

    [Fact]
    public async Task DocumentAsync_ImageBelongsToSecondCriminalParticipant_ReturnsBytesOnRepeatedCalls()
    {
        SetupCriminalDetail(new CriminalFileDetailResponse { JustinNo = FileId, CourtLevelCd = CriminalFileDetailResponseCourtLevelCd.P });
        SetupCriminalContent(
            new CfcAccusedFile { MdocJustinNo = FileId, PartId = "first-accused", CourtLevelCd = "P", Document = [] },
            new CfcAccusedFile
            {
                MdocJustinNo = FileId,
                PartId = "second-accused",
                CourtLevelCd = "P",
                Document = [new CfcDocument { ImageId = CriminalImageId, DocmId = "criminal-record-id" }]
            });
        _fixture.MockFileServicesClient.Setup(client => client.FilesDocumentAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV",
            CriminalImageId, "R", FileId, true, CorrelationId)).ReturnsAsync(() => CreateResponse());

        using var first = await _fixture.MockFilesService.Object.DocumentAsync(CriminalImageId, true, FileId, CorrelationId);
        using var second = await _fixture.MockFilesService.Object.DocumentAsync(CriminalImageId, true, FileId, CorrelationId);

        Assert.Equal(1, first.Stream.Length);
        Assert.Equal(1, second.Stream.Length);
        _fixture.MockFileServicesClient.Verify(client => client.FilesCriminalGetAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV", FileId), Times.Once);
        _fixture.MockFileServicesClient.Verify(client => client.FilesCriminalFilecontentAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV", null, null, null, null, FileId), Times.Once);
    }

    [Theory]
    [InlineData(CriminalImageId)]
    [InlineData("criminal-record-id")]
    [InlineData("first-accused")]
    public async Task DocumentAsync_UnverifiedCriminalIdentifier_RejectsBeforeRequestingBytes(string documentId)
    {
        SetupCriminalDetail(new CriminalFileDetailResponse { JustinNo = FileId });
        SetupCriminalContent(
            new CfcAccusedFile
            {
                MdocJustinNo = FileId,
                PartId = "first-accused",
                Document = [new CfcDocument { ImageId = "other-image", DocmId = "criminal-record-id" }]
            },
            new CfcAccusedFile
            {
                MdocJustinNo = "unrelated-file",
                CourtLevelCd = "S",
                Document = [new CfcDocument { ImageId = CriminalImageId }]
            });

        await Assert.ThrowsAsync<NotFoundException>(() => _fixture.MockFilesService.Object.DocumentAsync(documentId, true, FileId));

        VerifyNoBytesRequested();
    }

    [Theory]
    [InlineData(CriminalFileDetailResponseCourtLevelCd.S)]
    [InlineData(CriminalFileDetailResponseCourtLevelCd.A)]
    public async Task DocumentAsync_ProhibitedCriminalDetail_DeniesBeforeLookingUpContent(CriminalFileDetailResponseCourtLevelCd courtLevel)
    {
        SetupCriminalDetail(new CriminalFileDetailResponse { JustinNo = FileId, CourtLevelCd = courtLevel });

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => _fixture.MockFilesService.Object.DocumentAsync(CriminalImageId, true, FileId));

        VerifyNoBytesRequested();
    }

    [Fact]
    public async Task DocumentAsync_ProhibitedCriminalContentMatch_DeniesAcrossAllMatchingParticipants()
    {
        SetupCriminalDetail(new CriminalFileDetailResponse { JustinNo = FileId });
        SetupCriminalContent(
            new CfcAccusedFile { MdocJustinNo = FileId, Document = [new CfcDocument { ImageId = CriminalImageId }] },
            new CfcAccusedFile
            {
                MdocJustinNo = FileId,
                CourtLevelCd = "A"
            });

        await Assert.ThrowsAnyAsync<NotAuthorizedException>(() => _fixture.MockFilesService.Object.DocumentAsync(CriminalImageId, true, FileId));

        VerifyNoBytesRequested();
    }

    [Fact]
    public async Task DocumentAsync_MissingParent_ReturnsNotFoundWithoutRequestingBytes()
    {
        SetupCivilDetail(null);

        await Assert.ThrowsAsync<NotFoundException>(() => _fixture.MockFilesService.Object.DocumentAsync(CivilDocumentId, false, FileId));

        VerifyNoBytesRequested();
    }

    [Theory]
    [InlineData(CivilDocumentId)]
    [InlineData(CivilImageId)]
    [InlineData(ReferenceGuid)]
    public async Task DocumentAsync_IdentifierExistsInDetailForDifferentParent_DoesNotFetchBytes(string documentId)
    {
        SetupCivilDetail(new CivilFileDetailResponse
        {
            PhysicalFileId = "unrelated-file",
            CourtLevelCd = CivilFileDetailResponseCourtLevelCd.P,
            Document = [new CvfcDocument3 { CivilDocumentId = CivilDocumentId, ImageId = CivilImageId }],
            ReferenceDocument = [new CvfcRefDocument3 { ObjectGuid = ReferenceGuid }]
        });

        await Assert.ThrowsAsync<NotFoundException>(() => _fixture.MockFilesService.Object.DocumentAsync(documentId, false, FileId));

        VerifyNoBytesRequested();
    }

    [Theory]
    [InlineData(404)]
    [InlineData(500)]
    public async Task DocumentAsync_UpstreamByteRetrievalFails_PropagatesOriginalError(int status)
    {
        SetupCivilDetail(new CivilFileDetailResponse
        {
            PhysicalFileId = FileId,
            CourtLevelCd = (CivilFileDetailResponseCourtLevelCd)99,
            Document = [new CvfcDocument3 { CivilDocumentId = CivilDocumentId }]
        });
        var upstreamError = new ApiException("Upstream failure", status, null, null, null);
        _fixture.MockFileServicesClient.Setup(client => client.FilesDocumentAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV",
            CivilDocumentId, "I", FileId, true, CorrelationId)).ThrowsAsync(upstreamError);

        var error = await Assert.ThrowsAsync<ApiException>(() => _fixture.MockFilesService.Object.DocumentAsync(CivilDocumentId, false, FileId, CorrelationId));

        Assert.Same(upstreamError, error);
    }

    [Fact]
    public async Task DocumentAsync_MetadataRetrievalFails_PropagatesOriginalErrorWithoutRequestingBytes()
    {
        var upstreamError = new ApiException("Upstream failure", 500, null, null, null);
        _fixture.MockFileServicesClient.Setup(client => client.FilesCivilGetAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV", FileId))
            .ThrowsAsync(upstreamError);

        var error = await Assert.ThrowsAsync<ApiException>(() => _fixture.MockFilesService.Object.DocumentAsync(CivilDocumentId, false, FileId));

        Assert.Same(upstreamError, error);
        VerifyNoBytesRequested();
    }

    private void SetupCivilDetail(CivilFileDetailResponse detail) =>
        _fixture.MockFileServicesClient.Setup(client => client.FilesCivilGetAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV", FileId)).ReturnsAsync(detail);

    private void SetupCivilContent(params CvfcCivilFile[] files) =>
        _fixture.MockFileServicesClient.Setup(client => client.FilesCivilFilecontentAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV", null, null, null, null, FileId))
            .ReturnsAsync(new CivilFileContent { CivilFile = files });

    private void SetupCriminalDetail(CriminalFileDetailResponse detail) =>
        _fixture.MockFileServicesClient.Setup(client => client.FilesCriminalGetAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV", FileId)).ReturnsAsync(detail);

    private void SetupCriminalContent(params CfcAccusedFile[] files) =>
        _fixture.MockFileServicesClient.Setup(client => client.FilesCriminalFilecontentAsync(
            _fixture.Principal.AgencyCode(), _fixture.Principal.ParticipantId(), "SCV", null, null, null, null, FileId))
            .ReturnsAsync(new CriminalFileContent { AccusedFile = files });

    private void VerifyNoBytesRequested() =>
        _fixture.MockFileServicesClient.Verify(client => client.FilesDocumentAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<bool?>(), It.IsAny<string>()), Times.Never);

    private static FileResponse CreateResponse() => new(200, null, new MemoryStream([1]), null, null);

    public void Dispose() => _fixture.Dispose();
}
