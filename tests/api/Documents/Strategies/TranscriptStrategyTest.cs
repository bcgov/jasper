using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DARSCommon.Clients.TranscriptsServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Scv.Api.Documents.Strategies;
using Scv.Api.Services;
using Scv.Api.Services.Files;
using Scv.Core.Exceptions;
using Scv.Core.Helpers;
using Scv.Models.Document;
using tests.api.Services;
using Xunit;
using DarsDocument = DARSCommon.Clients.TranscriptsServices.Documents;

namespace tests.api.Documents.Strategies;

public class TranscriptStrategyTest : ServiceTestBase
{
    private Mock<TranscriptsServicesClient> _mockTranscriptsClient;
    private Mock<ILogger<TranscriptStrategy>> _mockLogger;
    private readonly string _fakeContent = "PDF transcript content";
    private readonly byte[] _fakeContentBytes;
    private static readonly string[] value = ["application/pdf"];
    private static readonly string[] valueArray = ["inline; filename=transcript.pdf"];

    public TranscriptStrategyTest()
    {
        _fakeContentBytes = Encoding.UTF8.GetBytes(_fakeContent);
        SetupTranscriptsClient();
    }

    private DarsService CreateService() => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["DARS:LogsheetUrl"] = "https://logsheet.example.com"
        }).Build(),
        Mock.Of<ILogger<DarsService>>(), null, _mockTranscriptsClient.Object, null);

    private void SetupOrder(int orderId, int documentId, Files[] files, int[] fileIds, bool includeOtherDocument = false)
    {
        var documents = new List<DarsDocument>
        {
            new()
            {
                Id = documentId,
                OrderId = orderId,
                Appearances = Array.ConvertAll(fileIds, fileId => new Appearances { FileId = fileId })
            }
        };
        if (includeOtherDocument)
            documents.Add(new DarsDocument { Id = documentId + 1, OrderId = orderId, Appearances = [new Appearances { FileId = 3 }] });

        _mockTranscriptsClient.Setup(client => client.GetByOrderIdBaseAsync(orderId.ToString(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SwaggerResponse<TranscriptsOrdersOrderIdGetOKResponseContent>(200, new Dictionary<string, IEnumerable<string>>(), new()
            {
                Id = orderId,
                Files = files,
                Documents = documents
            }));
    }

    private void SetupTranscriptsClient()
    {
        var claims = new List<Claim>
        {
            new(CustomClaimTypes.JudgeId, 1.ToString()),
            new(CustomClaimTypes.JcAgencyCode, "TESTAGENCY"),
            new(CustomClaimTypes.JcParticipantId, "TESTPART"),
        };

        _mockTranscriptsClient = new Mock<TranscriptsServicesClient>(MockBehavior.Strict, this.HttpClient);
        _mockLogger = new Mock<ILogger<TranscriptStrategy>>();
        SetupOrder(123, 456, [new Files { Id = 1, PhysicalFileId = "100", CourtLevelCd = "P" }], [1]);
        SetupOrder(789, 101112, [new Files { Id = 2, MDocJustinNo = "700", CourtLevelCd = "P" }], [2]);

        _mockTranscriptsClient.Setup(c => c.GetAttachmentBaseAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync((string orderId, string documentId, System.Threading.CancellationToken cancellationToken) =>
            {
                var stream = new MemoryStream(_fakeContentBytes);
                return new FileResponse(
                    200,
                    new Dictionary<string, IEnumerable<string>>
                    {
                        { "Content-Type", value },
                        { "Content-Length", new [] { _fakeContentBytes.Length.ToString() } },
                        { "Content-Disposition", valueArray }
                    },
                    stream,
                    null,
                    null
                );
            });
    }

    [Fact]
    public async Task Invoke_ReturnsMemoryStreamWithDocumentContent()
    {
        // Arrange
        var fakeOrderId = "123";
        var fakeDocumentId = "456";
        var documentRequest = new PdfDocumentRequestDetails
        {
            OrderId = fakeOrderId,
            DocumentId = fakeDocumentId
        };

        var strategy = new TranscriptStrategy(
            _mockTranscriptsClient.Object,
            _mockLogger.Object,
            CreateService);

        // Act
        var resultStream = await strategy.Invoke(documentRequest);

        // Assert
        Assert.NotNull(resultStream);
        resultStream.Position = 0;
        var resultBytes = resultStream.ToArray();
        Assert.Equal(_fakeContentBytes, resultBytes);

        _mockTranscriptsClient.Verify(c => c.GetAttachmentBaseAsync(
            fakeOrderId,
            fakeDocumentId,
            It.IsAny<System.Threading.CancellationToken>()), Times.Once);
    }

    [Fact]
    public void Type_ReturnsTranscript()
    {
        // Arrange
        var strategy = new TranscriptStrategy(
            _mockTranscriptsClient.Object,
            _mockLogger.Object,
            CreateService);

        // Act
        var type = strategy.Type;

        // Assert
        Assert.Equal(DocumentType.Transcript, type);
    }

    [Fact]
    public async Task Invoke_WithNullOrderId_ThrowsException()
    {
        // Arrange
        var documentRequest = new PdfDocumentRequestDetails
        {
            OrderId = null,
            DocumentId = "456"
        };

        var strategy = new TranscriptStrategy(
            _mockTranscriptsClient.Object,
            _mockLogger.Object,
            CreateService);

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await strategy.Invoke(documentRequest));
    }

    [Fact]
    public async Task Invoke_WithNullDocumentId_ThrowsException()
    {
        // Arrange
        var documentRequest = new PdfDocumentRequestDetails
        {
            OrderId = "123",
            DocumentId = null
        };

        var strategy = new TranscriptStrategy(
            _mockTranscriptsClient.Object,
            _mockLogger.Object,
            CreateService);

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await strategy.Invoke(documentRequest));
    }

    [Fact]
    public async Task Invoke_CallsGetAttachmentWithCorrectParameters()
    {
        // Arrange
        var expectedOrderId = "789";
        var expectedDocumentId = "101112";
        var documentRequest = new PdfDocumentRequestDetails
        {
            OrderId = expectedOrderId,
            DocumentId = expectedDocumentId
        };

        var strategy = new TranscriptStrategy(
            _mockTranscriptsClient.Object,
            _mockLogger.Object,
            CreateService);

        // Act
        await strategy.Invoke(documentRequest);

        // Assert
        _mockTranscriptsClient.Verify(c => c.GetAttachmentBaseAsync(
            expectedOrderId,
            expectedDocumentId,
            It.IsAny<System.Threading.CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Invoke_ResetsStreamPosition()
    {
        // Arrange
        var documentRequest = new PdfDocumentRequestDetails
        {
            OrderId = "123",
            DocumentId = "456"
        };

        var strategy = new TranscriptStrategy(
            _mockTranscriptsClient.Object,
            _mockLogger.Object,
            CreateService);

        // Act
        var resultStream = await strategy.Invoke(documentRequest);

        // Assert
        Assert.Equal(0, resultStream.Position);
    }

    [Fact]
    public async Task Invoke_LogsInformationMessages()
    {
        // Arrange
        var orderId = "123";
        var documentId = "456";
        var documentRequest = new PdfDocumentRequestDetails
        {
            OrderId = orderId,
            DocumentId = documentId
        };

        var strategy = new TranscriptStrategy(
            _mockTranscriptsClient.Object,
            _mockLogger.Object,
            CreateService);

        // Act
        await strategy.Invoke(documentRequest);

        // Assert
        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString().Contains("Fetching transcript attachment")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception, string>>()),
            Times.Once);

        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString().Contains("Transcript response - OrderId")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task Invoke_WithLargeDocument_ReturnsCompleteContent()
    {
        // Arrange
        var largeFakeContent = new byte[1024 * 1024]; // 1 MB
        new Random().NextBytes(largeFakeContent);

        _mockTranscriptsClient.Setup(c => c.GetAttachmentBaseAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync((string orderId, string documentId, System.Threading.CancellationToken cancellationToken) =>
            {
                var stream = new MemoryStream(largeFakeContent);
                return new FileResponse(
                    200,
                    new Dictionary<string, IEnumerable<string>>
                    {
                        { "Content-Type", value },
                        { "Content-Length", new [] { largeFakeContent.Length.ToString() } }
                    },
                    stream,
                    null,
                    null
                );
            });

        var documentRequest = new PdfDocumentRequestDetails
        {
            OrderId = "123",
            DocumentId = "456"
        };

        var strategy = new TranscriptStrategy(
            _mockTranscriptsClient.Object,
            _mockLogger.Object,
            CreateService);

        // Act
        var resultStream = await strategy.Invoke(documentRequest);

        // Assert
        Assert.NotNull(resultStream);
        Assert.Equal(largeFakeContent.Length, resultStream.Length);
        resultStream.Position = 0;
        var resultBytes = resultStream.ToArray();
        Assert.Equal(largeFakeContent, resultBytes);
    }

    [Fact]
    public async Task Invoke_AllowsMultipleAssociatedFilesIncludingMissingCourtLevel()
    {
        SetupOrder(123, 456,
            [new Files { Id = 1, PhysicalFileId = "100", CourtLevelCd = "P" }, new Files { Id = 2, MDocJustinNo = "200" },
                new Files { Id = 3, PhysicalFileId = "300", CourtLevelCd = "S" }],
            [1, 2], includeOtherDocument: true);

        var strategy = new TranscriptStrategy(_mockTranscriptsClient.Object, _mockLogger.Object, CreateService);

        await using var stream = await strategy.Invoke(new PdfDocumentRequestDetails { OrderId = "123", DocumentId = "456" });

        Assert.Equal(0, stream.Position);
        Assert.Equal(_fakeContentBytes, stream.ToArray());
        _mockTranscriptsClient.Verify(client => client.GetByOrderIdBaseAsync("123", true, It.IsAny<CancellationToken>()), Times.Once);
        _mockTranscriptsClient.Verify(client => client.GetAttachmentBaseAsync("123", "456", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("S", false)]
    [InlineData("A", false)]
    [InlineData("S", true)]
    [InlineData("A", true)]
    public async Task Invoke_ProhibitedAttachmentIsDeniedBeforeFetchingBytes(string level, bool mixed)
    {
        SetupOrder(123, 456,
            [new Files { Id = 1, PhysicalFileId = "100", CourtLevelCd = "P" },
                new Files { Id = 2, MDocJustinNo = "200", CourtLevelCd = level }],
            mixed ? [1, 2] : [2]);
        var strategy = new TranscriptStrategy(_mockTranscriptsClient.Object, _mockLogger.Object, CreateService);

        await Assert.ThrowsAsync<CourtFileDeniedException>(() => strategy.Invoke(new PdfDocumentRequestDetails
        {
            OrderId = "123",
            DocumentId = "456",
            FileId = "100"
        }));

        _mockTranscriptsClient.Verify(client => client.GetAttachmentBaseAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(100, false)]
    [InlineData(null, false)]
    public async Task Invoke_ResolvesMissingChildrenThroughRequestedDocumentAppearances(int? darsFileId, bool allowed)
    {
        SetupOrder(123, 456, [new Files { Id = 1, PhysicalFileId = "100", CourtLevelCd = "P" }], []);
        _mockTranscriptsClient.Setup(client => client.GetAppearancesBaseAsync("123", "456", null, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SwaggerResponse<ICollection<Appearances>>(200, new Dictionary<string, IEnumerable<string>>(),
                darsFileId.HasValue ? [new Appearances { FileId = darsFileId }] : []));
        var strategy = new TranscriptStrategy(_mockTranscriptsClient.Object, _mockLogger.Object, CreateService);
        var documentRequest = new PdfDocumentRequestDetails { OrderId = "123", DocumentId = "456" };

        if (allowed)
        {
            await using var stream = await strategy.Invoke(documentRequest);
            Assert.Equal(_fakeContentBytes, stream.ToArray());
        }
        else
        {
            await Assert.ThrowsAsync<NotFoundException>(() => strategy.Invoke(documentRequest));
            _mockTranscriptsClient.Verify(client => client.GetAttachmentBaseAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }
}
