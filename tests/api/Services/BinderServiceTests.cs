using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using JCCommon.Clients.FileServices;
using LazyCache;
using LazyCache.Providers;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Moq;
using Scv.Api.Controllers;
using Scv.Api.Documents;
using Scv.Api.Infrastructure.Mappings;
using Scv.Api.Infrastructure.Middleware;
using Scv.Api.Processors;
using Scv.Api.Services;
using Scv.Api.Services.Files;
using Scv.Api.Validators;
using Scv.Core.Exceptions;
using Scv.Core.Helpers;
using Scv.Core.Helpers.Extensions;
using Scv.Core.Infrastructure;
using Scv.Db.Contants;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models;
using Scv.Models.Binder;
using Scv.Models.Document;
using tests.api.Fixtures;
using Xunit;
using Transcripts = DARSCommon.Clients.TranscriptsServices;

namespace tests.api.Services;

public class BinderServiceTests
{
    private readonly Bogus.Faker _faker;
    private readonly Mock<IRepositoryBase<Binder>> _mockBinderRepo;
    private readonly Mock<IBinderFactory> _mockBinderFactory;
    private readonly Mock<IDocumentMerger> _mockDocumentMerger = new();
    private readonly Mock<ILogger<BinderService>> _mockLogger;
    private readonly IMapper _mapper;
    private readonly BinderService _binderService;

    public BinderServiceTests()
    {
        _faker = new Bogus.Faker();

        // Setup Cache
        var cachingService = new CachingService(new Lazy<ICacheProvider>(() =>
            new MemoryCacheProvider(new MemoryCache(new MemoryCacheOptions()))));

        // IMapper setup
        var config = new TypeAdapterConfig();
        config.Apply(new BinderMapping());
        _mapper = new Mapper(config);

        // ILogger setup
        _mockLogger = new Mock<ILogger<BinderService>>();

        _mockBinderRepo = new Mock<IRepositoryBase<Binder>>();
        _mockBinderFactory = new Mock<IBinderFactory>();

        _binderService = new BinderService(
            cachingService,
            _mapper,
            _mockLogger.Object,
            _mockBinderRepo.Object,
            _mockBinderFactory.Object,
            _mockDocumentMerger.Object);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DocumentBundle_OrdinaryFileDeniedByMerger_PropagatesDenial(bool create)
    {
        var binder = CreateSampleBinders(1)[0];
        binder.Labels[LabelConstants.IS_CRIMINAL] = "true";
        binder.Documents[0].DocumentType = (int)DocumentType.File;
        binder.Documents[0].ImageId = "image";
        var dto = _mapper.Map<BinderDto>(binder);
        SetupBundleLookup(binder);
        var processor = new Mock<IBinderProcessor>();
        processor.SetupGet(value => value.Binder).Returns(dto);
        processor.Setup(value => value.ProcessAsync()).ReturnsAsync(OperationResult.Success());
        _mockBinderFactory.Setup(factory => factory.Create(It.IsAny<BinderDto>())).Returns(processor.Object);
        var denial = new CourtFileDeniedException();
        _mockDocumentMerger.Setup(merger => merger.MergeDocuments(
            It.Is<PdfDocumentRequest[]>(requests => requests.Length == 1 && requests[0].Type == DocumentType.File)))
            .ThrowsAsync(denial);

        var error = await Assert.ThrowsAsync<CourtFileDeniedException>(() => create
            ? _binderService.CreateDocumentBundle([binder.Labels])
            : _binderService.ViewDocumentBundle([binder.Labels]));

        Assert.Same(denial, error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DocumentBundle_TranscriptDenialRejectsMixedJudicialBinder(bool create)
    {
        var binder = CreateSampleBinders(1, includeJudgeId: true)[0];
        binder.Labels[LabelConstants.COURT_CLASS_CD] = "F";
        binder.Labels[LabelConstants.IS_CRIMINAL] = "false";
        binder.Documents[0].DocumentType = (int)DocumentType.File;
        binder.Documents[0].ImageId = "allowed-image";
        binder.Documents.Add(new() { DocumentId = "456", OrderId = "123", Order = 1, DocumentType = (int)DocumentType.Transcript });
        SetupBundleLookup(binder);
        SetupBundleProcessor(binder, OperationResult.Success());
        var denial = new CourtFileDeniedException();
        _mockDocumentMerger.Setup(merger => merger.MergeDocuments(It.Is<PdfDocumentRequest[]>(requests =>
            requests.Length == 2 && requests.Any(request => request.Type == DocumentType.File) &&
            requests.Any(request => request.Type == DocumentType.Transcript && request.Data.OrderId == "123" && request.Data.DocumentId == "456"))))
            .ThrowsAsync(denial);

        var error = await Assert.ThrowsAsync<CourtFileDeniedException>(() => create
            ? _binderService.CreateDocumentBundle([binder.Labels])
            : _binderService.ViewDocumentBundle([binder.Labels]));

        Assert.Same(denial, error);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "stale-image")]
    public async Task DocumentBundle_JudicialRefreshDeniesFileWithStaleMetadata_RejectsWholeBundle(bool create, string imageId)
    {
        using var fixture = new FilesServiceFixture();
        var binders = CreateSampleBinders(2);
        var provincial = binders[0];
        var prohibited = binders[1];
        var fileId = prohibited.Labels[LabelConstants.PHYSICAL_FILE_ID];
        provincial.Documents[0].DocumentType = (int)DocumentType.File;
        provincial.Documents[0].ImageId = "provincial-image";
        provincial.Documents[0].Category = DocumentCategories.INITIATING;
        prohibited.Documents[0].DocumentType = (int)DocumentType.File;
        prohibited.Documents[0].ImageId = imageId;
        prohibited.Documents[0].Category = imageId == null ? DocumentCategories.INITIATING : DocumentCategories.ORDERS;
        var filters = new Dictionary<string, List<string>> { ["category"] = [DocumentCategories.INITIATING] };
        SetupBundleLookup(provincial, prohibited);
        var provincialProcessor = SetupBundleProcessor(provincial, OperationResult.Success());

        fixture.MockFileServicesClient.Setup(client => client.FilesCivilGetAsync(
            fixture.Principal.AgencyCode(), fixture.Principal.ParticipantId(), "SCV", fileId))
            .ReturnsAsync(new CivilFileDetailResponse { PhysicalFileId = fileId, CourtLevelCd = CivilFileDetailResponseCourtLevelCd.S });
        fixture.MockFileServicesClient.Setup(client => client.FilesCivilFilecontentAsync(
            fixture.Principal.AgencyCode(), fixture.Principal.ParticipantId(), "SCV", null, null, null, null, fileId))
            .ReturnsAsync(new CivilFileContent());
        _mockBinderFactory.Setup(factory => factory.Create(It.Is<BinderDto>(dto => dto.Id == prohibited.Id)))
            .Returns((BinderDto dto) => new JudicialBinderProcessor(fixture.MockFileServicesClient.Object,
                fixture.Principal, null, dto, _mapper, fixture.MockConfiguration.Object, null, fixture.MockFilesService.Object.Civil));

        var error = await Assert.ThrowsAsync<CourtFileDeniedException>(() => create
            ? _binderService.CreateDocumentBundle([provincial.Labels, prohibited.Labels], filters)
            : _binderService.ViewDocumentBundle([provincial.Labels, prohibited.Labels], filters));

        Assert.Equal(CourtFileAccess.DeniedMessage, error.Message);
        provincialProcessor.Verify(value => value.ProcessAsync(), Times.Once);
        _mockDocumentMerger.Verify(merger => merger.MergeDocuments(It.IsAny<PdfDocumentRequest[]>()), Times.Never);
    }

    [Fact]
    public async Task ViewDocumentBundle_UnrelatedRefreshFailure_SkipsFailedBinderAndFiltersAndOrdersDocuments()
    {
        var binders = CreateSampleBinders(2);
        var failed = binders[0];
        var successful = binders[1];
        successful.Documents =
        [
            new() { DocumentId = "motion", DocumentType = (int)DocumentType.File, ImageId = "image-1", Category = DocumentCategories.MOTIONS },
            new() { DocumentId = "order", DocumentType = (int)DocumentType.File, ImageId = "image-2", Category = DocumentCategories.ORDERS },
            new() { DocumentId = "initiating", DocumentType = (int)DocumentType.File, ImageId = "image-3", Category = DocumentCategories.INITIATING }
        ];
        var filters = new Dictionary<string, List<string>> { ["category"] = [DocumentCategories.MOTIONS, DocumentCategories.INITIATING] };
        SetupBundleLookup(failed, successful);
        var failedProcessor = SetupBundleProcessor(failed, OperationResult.Failure("Metadata unavailable."));
        SetupBundleProcessor(successful, OperationResult.Success());
        var merged = new PdfDocumentResponse();
        PdfDocumentRequest[] mergedRequests = null;
        _mockDocumentMerger.Setup(merger => merger.MergeDocuments(It.IsAny<PdfDocumentRequest[]>()))
            .Callback<PdfDocumentRequest[]>(requests => mergedRequests = requests)
            .ReturnsAsync(merged);

        var result = await _binderService.ViewDocumentBundle([failed.Labels, successful.Labels], filters);

        Assert.True(result.Succeeded);
        Assert.Same(merged, result.Payload.PdfResponse);
        var returnedBinder = Assert.Single(result.Payload.Binders);
        Assert.Equal(successful.Id, returnedBinder.Id);
        var expectedOrder = new[] { "initiating", "motion" };
        Assert.Equal(expectedOrder, returnedBinder.Documents.Select(doc => doc.DocumentId));
        Assert.Equal(expectedOrder, mergedRequests.Select(request =>
            Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(request.Data.DocumentId))));
        failedProcessor.Verify(value => value.ProcessAsync(), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_CourtFileDeniedDuringRefresh_PropagatesDenial()
    {
        var dto = _mapper.Map<BinderDto>(CreateSampleBinders(1)[0]);
        var processor = new Mock<IBinderProcessor>();
        processor.Setup(value => value.ValidateAsync()).ReturnsAsync(OperationResult.Success());
        processor.Setup(value => value.PreProcessAsync()).Returns(Task.CompletedTask);
        processor.Setup(value => value.ProcessAsync()).ThrowsAsync(new CourtFileDeniedException());
        _mockBinderFactory.Setup(factory => factory.Create(dto)).Returns(processor.Object);

        await Assert.ThrowsAsync<CourtFileDeniedException>(() => _binderService.UpdateAsync(dto));

        _mockBinderRepo.Verify(repo => repo.UpdateAsync(It.IsAny<Binder>()), Times.Never);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JudicialBinder_AuthorizesOnlySelectedTranscripts(bool selectProhibitedTranscript)
    {
        using var files = new FilesServiceFixture();
        using var httpClient = new HttpClient();
        var transcripts = new Mock<Transcripts.TranscriptsServicesClient>(MockBehavior.Strict, httpClient);
        var binder = SetUpJudicialTranscriptBinder(files, transcripts, CivilFileDetailResponseCourtLevelCd.P);
        if (!selectProhibitedTranscript)
            binder.Documents[0].DocumentId = "457";

        var dto = _mapper.Map<BinderDto>(binder);
        if (selectProhibitedTranscript)
        {
            var controller = new BindersController(_binderService);
            var middleware = new ErrorHandlingMiddleware(async _ =>
            {
                await controller.UpdateBinder(dto);
            }, Mock.Of<IWebHostEnvironment>(), Mock.Of<ILogger<ErrorHandlingMiddleware>>(), Options.Create(new JsonOptions()));
            using var body = new MemoryStream();
            var context = new DefaultHttpContext { Response = { Body = body } };

            await middleware.Invoke(context, null);

            Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
            _mockBinderRepo.Verify(repo => repo.UpdateAsync(It.IsAny<Binder>()), Times.Never);
        }
        else
        {
            var processor = _mockBinderFactory.Object.Create(dto);
            Assert.IsType<JudicialBinderProcessor>(processor);
            Assert.True((await processor.ValidateAsync()).Succeeded);
        }

        transcripts.Verify(c => c.GetCompletedDocumentsBaseAsync(null, "100", true, null, null, null, It.IsAny<CancellationToken>()), Times.Once);
        transcripts.Verify(c => c.GetByOrderIdBaseAsync("123", true, It.IsAny<CancellationToken>()), Times.Once);
        transcripts.Verify(c => c.GetAttachmentBaseAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteAsync_ProhibitedTranscriptRequiresOwnerAndFileScopedMembership()
    {
        using var files = new FilesServiceFixture();
        using var httpClient = new HttpClient();
        var transcripts = new Mock<Transcripts.TranscriptsServicesClient>(MockBehavior.Strict, httpClient);
        var binder = SetUpJudicialTranscriptBinder(files, transcripts, CivilFileDetailResponseCourtLevelCd.S);

        binder.Labels[LabelConstants.JUDGE_ID] = "other-judge";
        var otherOwner = await _binderService.DeleteAsync(binder.Id);
        Assert.False(otherOwner.Succeeded);
        Assert.Contains("Current user does not have access to this binder.", otherOwner.Errors);
        transcripts.VerifyNoOtherCalls();

        binder.Labels[LabelConstants.JUDGE_ID] = "judge-1";
        binder.Documents[0].OrderId = "999";
        var nonMember = await _binderService.DeleteAsync(binder.Id);
        Assert.False(nonMember.Succeeded);
        Assert.Contains("Transcript with OrderId 999 and DocumentId 456 not found in completed transcripts.", nonMember.Errors);
        _mockBinderRepo.Verify(repo => repo.DeleteAsync(It.IsAny<Binder>()), Times.Never);

        binder.Documents[0].OrderId = "123";
        Assert.True((await _binderService.DeleteAsync(binder.Id)).Succeeded);
        _mockBinderRepo.Verify(repo => repo.DeleteAsync(binder), Times.Once);
        transcripts.Verify(c => c.GetCompletedDocumentsBaseAsync(null, "100", true, null, null, null, It.IsAny<CancellationToken>()), Times.Exactly(2));
        transcripts.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProhibitedBinder_ContentOperationsDenyWhileOwnerCanDelete(bool criminal)
    {
        using var fixture = new FilesServiceFixture();
        fixture.WithClaims(
            new Claim(CustomClaimTypes.UserId, "judge-1"),
            new Claim(CustomClaimTypes.JcAgencyCode, "agency-1"),
            new Claim(CustomClaimTypes.JcParticipantId, "caller-1"));
        var binder = CreateSampleBinders(1)[0];
        binder.Id = "507f1f77bcf86cd799439011";
        binder.Upd_Dtm = DateTime.MaxValue;
        binder.Labels[LabelConstants.JUDGE_ID] = "judge-1";
        binder.Labels[LabelConstants.COURT_CLASS_CD] = criminal ? "A" : "C";
        binder.Labels[LabelConstants.COURT_LEVEL_CD] = "P";
        binder.Labels[LabelConstants.PARTICIPANT_ID] = "part-1";
        binder.Labels[LabelConstants.APPEARANCE_ID] = "250";
        var fileId = binder.Labels[LabelConstants.PHYSICAL_FILE_ID];
        if (criminal)
        {
            fixture.MockConfiguration.Setup(c => c.GetSection("KEY_DOCS_BINDER_REFRESH_HOURS"))
                .Returns(Mock.Of<IConfigurationSection>(s => s.Value == "12"));
            fixture.MockFileServicesClient.Setup(c => c.FilesCriminalFilecontentAsync(
                "agency-1", "caller-1", "SCV", null, null, null, null, fileId))
                .ReturnsAsync(new CriminalFileContent
                {
                    AccusedFile = [new CfcAccusedFile { MdocJustinNo = fileId, PartId = "part-1", CourtLevelCd = "S" }]
                });
        }
        else
        {
            fixture.MockFileServicesClient.Setup(c => c.FilesCivilGetAsync("agency-1", "caller-1", "SCV", fileId))
                .ReturnsAsync(new CivilFileDetailResponse
                {
                    PhysicalFileId = fileId,
                    CourtLevelCd = CivilFileDetailResponseCourtLevelCd.S,
                    CourtClassCd = CivilFileDetailResponseCourtClassCd.C,
                    Appearance = [],
                    Document = [new CvfcDocument3 { CivilDocumentId = binder.Documents[0].DocumentId }],
                    ReferenceDocument = []
                });
        }

        SetUpRealBinderFactory(fixture);
        _mockBinderRepo.SetupSequence(repo => repo.FindAsync(CollectionNameConstants.BINDERS,
            It.IsAny<FilterDefinition<Binder>>(), It.IsAny<FindOptions>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(new List<Binder> { binder })
            .ReturnsAsync(new List<Binder>());
        _mockBinderRepo.Setup(repo => repo.GetByIdAsync(binder.Id)).ReturnsAsync(binder);
        var update = _mapper.Map<BinderDto>(binder);
        var create = _mapper.Map<BinderDto>(binder);
        create.Id = null;

        await Assert.ThrowsAsync<CourtFileDeniedException>(() => _binderService.GetByLabels(binder.Labels));
        await Assert.ThrowsAsync<CourtFileDeniedException>(() => _binderService.AddAsync(create));
        await Assert.ThrowsAsync<CourtFileDeniedException>(() => _binderService.UpdateAsync(update));

        Assert.Single(binder.Documents);
        _mockBinderRepo.Verify(repo => repo.AddAsync(It.IsAny<Binder>()), Times.Never);
        _mockBinderRepo.Verify(repo => repo.UpdateAsync(It.IsAny<Binder>()), Times.Never);
        fixture.MockDocumentConverter.Verify(c => c.GetCriminalDocuments(It.IsAny<CfcAccusedFile>()), Times.Never);

        if (!criminal)
        {
            binder.Labels[LabelConstants.JUDGE_ID] = "other-judge";
            var otherOwner = await _binderService.DeleteAsync(binder.Id);
            Assert.False(otherOwner.Succeeded);
            Assert.Contains("Current user does not have access to this binder.", otherOwner.Errors);
            _mockBinderRepo.Verify(repo => repo.DeleteAsync(It.IsAny<Binder>()), Times.Never);
            binder.Labels[LabelConstants.JUDGE_ID] = "judge-1";
        }

        Assert.True((await _binderService.DeleteAsync(binder.Id)).Succeeded);
        _mockBinderRepo.Verify(repo => repo.DeleteAsync(binder), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DocumentBundle_StaleKeyBinderWithMissingAccusedFile_DiscardsStoredDocuments(bool create)
    {
        using var fixture = new FilesServiceFixture();
        fixture.MockConfiguration.Setup(c => c.GetSection("KEY_DOCS_BINDER_REFRESH_HOURS"))
            .Returns(Mock.Of<IConfigurationSection>(s => s.Value == "12"));
        var binder = CreateSampleBinders(1)[0];
        binder.Labels[LabelConstants.COURT_CLASS_CD] = "A";
        binder.Labels[LabelConstants.PARTICIPANT_ID] = "part-1";
        binder.Labels[LabelConstants.APPEARANCE_ID] = "250";
        binder.Documents[0].DocumentType = (int)DocumentType.File;
        binder.Documents[0].ImageId = "stored-image";
        var fileId = binder.Labels[LabelConstants.PHYSICAL_FILE_ID];
        fixture.MockFileServicesClient.Setup(c => c.FilesCriminalFilecontentAsync(
            fixture.Principal.AgencyCode(), fixture.Principal.ParticipantId(), "SCV", null, null, null, null, fileId))
            .ReturnsAsync(new CriminalFileContent
            {
                AccusedFile = [new CfcAccusedFile { MdocJustinNo = fileId, PartId = "other-part" }]
            });
        _mockBinderRepo.Setup(repo => repo.FindAsync(CollectionNameConstants.BINDERS,
            It.IsAny<FilterDefinition<Binder>>(), It.IsAny<FindOptions>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(new List<Binder> { binder });
        SetUpRealBinderFactory(fixture);

        await Assert.ThrowsAsync<NotFoundException>(() => _binderService.GetByLabels(binder.Labels));
        var result = await (create
            ? _binderService.CreateDocumentBundle([binder.Labels])
            : _binderService.ViewDocumentBundle([binder.Labels]));

        Assert.False(result.Succeeded);
        Assert.Contains("No documents found to merge.", result.Errors);
        _mockDocumentMerger.Verify(merger => merger.MergeDocuments(It.IsAny<PdfDocumentRequest[]>()), Times.Never);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DocumentBundle_FreshKeyBinderDenied_RejectsWholeBundleWithoutRefreshing(bool create)
    {
        using var fixture = new FilesServiceFixture();
        fixture.MockConfiguration.Setup(c => c.GetSection("KEY_DOCS_BINDER_REFRESH_HOURS"))
            .Returns(Mock.Of<IConfigurationSection>(s => s.Value == "12"));
        var binders = CreateSampleBinders(2);
        for (var index = 0; index < binders.Count; index++)
        {
            var binder = binders[index];
            var fileId = binder.Labels[LabelConstants.PHYSICAL_FILE_ID];
            var courtLevel = index == 0 ? "P" : "A";
            binder.Upd_Dtm = DateTime.MaxValue;
            binder.Labels[LabelConstants.COURT_CLASS_CD] = "A";
            binder.Labels[LabelConstants.COURT_LEVEL_CD] = "P";
            binder.Labels[LabelConstants.PARTICIPANT_ID] = "part-1";
            binder.Labels[LabelConstants.APPEARANCE_ID] = "250";
            fixture.MockFileServicesClient.Setup(c => c.FilesCriminalFilecontentAsync(
                fixture.Principal.AgencyCode(), fixture.Principal.ParticipantId(), "SCV", null, null, null, null, fileId))
                .ReturnsAsync(new CriminalFileContent
                {
                    AccusedFile = [new CfcAccusedFile { MdocJustinNo = fileId, PartId = "part-1", CourtLevelCd = courtLevel }]
                });
        }
        SetupBundleLookup([.. binders]);
        SetUpRealBinderFactory(fixture);
        var contexts = binders.Select(binder => binder.Labels).ToList();

        await Assert.ThrowsAsync<CourtFileDeniedException>(() => create
            ? _binderService.CreateDocumentBundle(contexts)
            : _binderService.ViewDocumentBundle(contexts));

        fixture.MockDocumentConverter.Verify(c => c.GetCriminalDocuments(It.IsAny<CfcAccusedFile>()), Times.Never);
        _mockBinderRepo.Verify(repo => repo.UpdateAsync(It.IsAny<Binder>()), Times.Never);
        _mockDocumentMerger.Verify(merger => merger.MergeDocuments(It.IsAny<PdfDocumentRequest[]>()), Times.Never);
    }

    #region GetByLabels Tests

    [Fact]
    public async Task GetByLabels_WhenMatchingBindersExist_ShouldReturnPayload()
    {
        var labels = new Dictionary<string, string>
        {
            { LabelConstants.PHYSICAL_FILE_ID, "FILE-123" },
            { LabelConstants.COURT_CLASS_CD, "C" }
        };

        var processorMock = new Mock<IBinderProcessor>();
        processorMock
            .SetupGet(p => p.Binder)
            .Returns(new BinderDto { Labels = new Dictionary<string, string>(labels) });
        processorMock.Setup(p => p.ValidateAsync()).ReturnsAsync(OperationResult.Success());
        processorMock.Setup(p => p.PreProcessAsync()).Returns(Task.CompletedTask);

        _mockBinderFactory
            .Setup(f => f.Create(It.IsAny<Dictionary<string, string>>()))
            .Returns(processorMock.Object);

        var existingBinders = CreateSampleBinders(2);
        existingBinders[0].Labels[LabelConstants.PHYSICAL_FILE_ID] = "FILE-123";
        existingBinders[0].Labels[LabelConstants.COURT_CLASS_CD] = "C";
        existingBinders[1].Labels[LabelConstants.PHYSICAL_FILE_ID] = "FILE-123";
        existingBinders[1].Labels[LabelConstants.COURT_CLASS_CD] = "C";

        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                It.IsAny<FindOptions>(),
                It.IsAny<int?>(),
                It.IsAny<int?>()))
            .ReturnsAsync(existingBinders);

        var result = await _binderService.GetByLabels(labels);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Payload);
        Assert.Equal(2, result.Payload.Count);
    }

    [Fact]
    public async Task GetByLabels_WhenRepositoryThrows_ShouldPropagateException()
    {
        var labels = new Dictionary<string, string>
        {
            { LabelConstants.PHYSICAL_FILE_ID, "FILE-456" },
            { LabelConstants.COURT_CLASS_CD, "C" }
        };

        var processorMock = new Mock<IBinderProcessor>();
        processorMock
            .SetupGet(p => p.Binder)
            .Returns(new BinderDto { Labels = new Dictionary<string, string>(labels) });
        processorMock.Setup(p => p.ValidateAsync()).ReturnsAsync(OperationResult.Success());
        processorMock.Setup(p => p.PreProcessAsync()).Returns(Task.CompletedTask);

        _mockBinderFactory
            .Setup(f => f.Create(It.IsAny<Dictionary<string, string>>()))
            .Returns(processorMock.Object);

        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                It.IsAny<FindOptions>(),
                It.IsAny<int?>(),
                It.IsAny<int?>()))
            .ThrowsAsync(new Exception("db failure"));

        await Assert.ThrowsAsync<Exception>(() => _binderService.GetByLabels(labels));
    }

    #endregion

    #region SearchBinders Tests

    [Fact]
    public async Task SearchBinders_WithNullCriteria_ShouldUseDefaultCriteria()
    {
        var expectedBinders = CreateSampleBinders(3);
        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                null,
                100,
                null))
            .ReturnsAsync(expectedBinders);

        var result = await _binderService.SearchBinders(null);

        Assert.NotNull(result);
        Assert.Equal(3, result.Count);
        _mockBinderRepo.Verify(r => r.FindAsync(
            CollectionNameConstants.BINDERS,
            It.IsAny<FilterDefinition<Binder>>(),
            null,
            100,
            null), Times.Once);
    }

    [Fact]
    public async Task SearchBinders_WithLabelKeysExist_ShouldFilterCorrectly()
    {
        var criteria = new SearchBindersCriteria
        {
            LabelKeysExist = [LabelConstants.JUDGE_ID]
        };

        var expectedBinders = CreateSampleBinders(2, includeJudgeId: true);
        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                null,
                100,
                null))
            .ReturnsAsync(expectedBinders);

        var result = await _binderService.SearchBinders(criteria);

        Assert.NotNull(result);
        Assert.Equal(2, result.Count);
        Assert.All(result, b => Assert.True(b.Labels.ContainsKey(LabelConstants.JUDGE_ID)));
    }

    [Fact]
    public async Task SearchBinders_WithLabelMatches_ShouldFilterCorrectly()
    {
        var criteria = new SearchBindersCriteria
        {
            LabelMatches = new Dictionary<string, string>
            {
                { LabelConstants.PHYSICAL_FILE_ID, "FILE-123" }
            }
        };

        var expectedBinders = CreateSampleBinders(1);
        expectedBinders[0].Labels[LabelConstants.PHYSICAL_FILE_ID] = "FILE-123";

        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                null,
                100,
                null))
            .ReturnsAsync(expectedBinders);

        var result = await _binderService.SearchBinders(criteria);

        Assert.NotNull(result);
        Assert.Single(result);
        Assert.Equal("FILE-123", result[0].Labels[LabelConstants.PHYSICAL_FILE_ID]);
    }

    [Fact]
    public async Task SearchBinders_WithUpdatedBefore_ShouldFilterCorrectly()
    {
        var cutoffDate = DateTime.UtcNow.AddDays(-1);
        var criteria = new SearchBindersCriteria
        {
            UpdatedBefore = cutoffDate
        };

        var expectedBinders = CreateSampleBinders(2);
        expectedBinders[0].Upd_Dtm = DateTime.UtcNow.AddDays(-2);
        expectedBinders[1].Upd_Dtm = DateTime.UtcNow.AddDays(-3);

        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                null,
                100,
                null))
            .ReturnsAsync(expectedBinders);

        var result = await _binderService.SearchBinders(criteria);

        Assert.NotNull(result);
        Assert.Equal(2, result.Count);
        Assert.All(result, b => Assert.True(b.UpdatedDate < cutoffDate));
    }

    [Fact]
    public async Task SearchBinders_WithMultipleFilters_ShouldCombineCorrectly()
    {
        var cutoffDate = DateTime.UtcNow.AddDays(-1);
        var criteria = new SearchBindersCriteria
        {
            LabelKeysExist = [LabelConstants.JUDGE_ID],
            LabelMatches = new Dictionary<string, string>
            {
                { LabelConstants.COURT_CLASS_CD, "C" }
            },
            UpdatedBefore = cutoffDate
        };

        var expectedBinders = CreateSampleBinders(1, includeJudgeId: true);
        expectedBinders[0].Labels[LabelConstants.COURT_CLASS_CD] = "C";
        expectedBinders[0].Upd_Dtm = DateTime.UtcNow.AddDays(-2);

        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                null,
                100,
                null))
            .ReturnsAsync(expectedBinders);

        var result = await _binderService.SearchBinders(criteria);

        Assert.NotNull(result);
        Assert.Single(result);
        Assert.True(result[0].Labels.ContainsKey(LabelConstants.JUDGE_ID));
        Assert.Equal("C", result[0].Labels[LabelConstants.COURT_CLASS_CD]);
        Assert.True(result[0].UpdatedDate < cutoffDate);
    }

    [Fact]
    public async Task SearchBinders_WithLimitAndSkip_ShouldPaginateCorrectly()
    {
        var criteria = new SearchBindersCriteria
        {
            Limit = 10,
            Skip = 5
        };

        var expectedBinders = CreateSampleBinders(10);
        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                null,
                10,
                5))
            .ReturnsAsync(expectedBinders);

        var result = await _binderService.SearchBinders(criteria);

        Assert.NotNull(result);
        Assert.Equal(10, result.Count);
        _mockBinderRepo.Verify(r => r.FindAsync(
            CollectionNameConstants.BINDERS,
            It.IsAny<FilterDefinition<Binder>>(),
            null,
            10,
            5), Times.Once);
    }

    [Fact]
    public async Task SearchBinders_WithNoLimit_ShouldPassNullLimit()
    {
        var criteria = new SearchBindersCriteria
        {
            Limit = null
        };

        var expectedBinders = CreateSampleBinders(5);
        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                null,
                null,
                null))
            .ReturnsAsync(expectedBinders);

        var result = await _binderService.SearchBinders(criteria);

        Assert.NotNull(result);
        Assert.Equal(5, result.Count);
        _mockBinderRepo.Verify(r => r.FindAsync(
            CollectionNameConstants.BINDERS,
            It.IsAny<FilterDefinition<Binder>>(),
            null,
            null,
            null), Times.Once);
    }

    [Fact]
    public async Task SearchBinders_WhenNoResults_ShouldReturnEmptyList()
    {
        var criteria = new SearchBindersCriteria
        {
            LabelKeysExist = ["NON_EXISTENT_KEY"]
        };

        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                null,
                100,
                null))
            .ReturnsAsync([]);

        var result = await _binderService.SearchBinders(criteria);

        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task SearchBinders_ShouldLogInformationWithCriteria()
    {
        var criteria = new SearchBindersCriteria
        {
            LabelKeysExist = [LabelConstants.JUDGE_ID],
            LabelMatches = new Dictionary<string, string>
            {
                { LabelConstants.COURT_CLASS_CD, "C" }
            },
            UpdatedBefore = DateTime.UtcNow.AddDays(-1)
        };

        var expectedBinders = CreateSampleBinders(2);
        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                null,
                100,
                null))
            .ReturnsAsync(expectedBinders);

        var result = await _binderService.SearchBinders(criteria);

        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString().Contains("SearchBinders returned")),
                null,
                It.IsAny<Func<It.IsAnyType, Exception, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task SearchBinders_WithEmptyCriteria_ShouldReturnAllBinders()
    {
        var criteria = new SearchBindersCriteria();

        var expectedBinders = CreateSampleBinders(5);
        _mockBinderRepo
            .Setup(r => r.FindAsync(
                CollectionNameConstants.BINDERS,
                It.IsAny<FilterDefinition<Binder>>(),
                null,
                100,
                null))
            .ReturnsAsync(expectedBinders);

        var result = await _binderService.SearchBinders(criteria);

        Assert.NotNull(result);
        Assert.Equal(5, result.Count);
    }

    #endregion

    #region Helper Methods

    private Binder SetUpJudicialTranscriptBinder(FilesServiceFixture files,
        Mock<Transcripts.TranscriptsServicesClient> transcripts, CivilFileDetailResponseCourtLevelCd parentCourtLevel)
    {
        files.WithClaims(
            new Claim(CustomClaimTypes.UserId, "judge-1"),
            new Claim(CustomClaimTypes.JcAgencyCode, "agency-1"),
            new Claim(CustomClaimTypes.JcParticipantId, "caller-1"));
        files.MockFileServicesClient.Setup(c => c.FilesCivilGetAsync("agency-1", "caller-1", "SCV", "100"))
            .ReturnsAsync(new CivilFileDetailResponse
            {
                PhysicalFileId = "100",
                CourtLevelCd = parentCourtLevel,
                CourtClassCd = CivilFileDetailResponseCourtClassCd.F,
                Appearance = [],
                Document = [],
                ReferenceDocument = []
            });
        var binder = new Binder
        {
            Id = "507f1f77bcf86cd799439011",
            Labels = new Dictionary<string, string>
            {
                [LabelConstants.PHYSICAL_FILE_ID] = "100",
                [LabelConstants.COURT_CLASS_CD] = "F",
                [LabelConstants.JUDGE_ID] = "judge-1"
            },
            Documents = [new BinderDocument { OrderId = "123", DocumentId = "456", DocumentType = (int)DocumentType.Transcript }]
        };
        _mockBinderRepo.Setup(repo => repo.GetByIdAsync(binder.Id)).ReturnsAsync(binder);

        var prohibited = new Transcripts.Documents { Id = 456, OrderId = 123, Appearances = [new Transcripts.Appearances { FileId = 2 }] };
        var allowed = new Transcripts.Documents { Id = 457, OrderId = 123, Appearances = [new Transcripts.Appearances { FileId = 1 }] };
        var headers = new Dictionary<string, IEnumerable<string>>();
        transcripts.Setup(c => c.GetCompletedDocumentsBaseAsync(null, "100", true, null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Transcripts.SwaggerResponse<ICollection<Transcripts.Documents>>(200, headers, [prohibited, allowed]));
        transcripts.Setup(c => c.GetByOrderIdBaseAsync("123", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Transcripts.SwaggerResponse<Transcripts.TranscriptsOrdersOrderIdGetOKResponseContent>(200, headers, new()
            {
                Id = 123,
                Files = [new Transcripts.Files { Id = 1, PhysicalFileId = "100", CourtLevelCd = "P" },
                    new Transcripts.Files { Id = 2, PhysicalFileId = "200", CourtLevelCd = "S" }],
                Documents = [prohibited, allowed]
            }));

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["DARS:LogsheetUrl"] = "https://logsheet.example.com"
        }).Build();
        var dars = new DarsService(config, NullLogger<DarsService>.Instance, null, transcripts.Object, _mapper);
        SetUpRealBinderFactory(files, dars);
        return binder;
    }

    private void SetUpRealBinderFactory(FilesServiceFixture fixture, IDarsService darsService = null)
    {
        var factory = new BinderFactory(
            fixture.MockFileServicesClient.Object, fixture.Principal, NullLogger<BinderFactory>.Instance,
            new BinderDtoValidator(), fixture.MockConfiguration.Object, fixture.MockDocumentConverter.Object,
            _mapper, darsService ?? Mock.Of<IDarsService>(), fixture.MockFilesService.Object);
        _mockBinderFactory.Setup(f => f.Create(It.IsAny<Dictionary<string, string>>()))
            .Returns((Dictionary<string, string> labels) => factory.Create(labels));
        _mockBinderFactory.Setup(f => f.Create(It.IsAny<BinderDto>()))
            .Returns((BinderDto dto) => factory.Create(dto));
    }

    private void SetupBundleLookup(params Binder[] binders)
    {
        var lookupProcessor = new Mock<IBinderProcessor>();
        lookupProcessor.Setup(value => value.ValidateAsync()).ReturnsAsync(OperationResult.Success());
        lookupProcessor.Setup(value => value.PreProcessAsync()).Returns(Task.CompletedTask);
        _mockBinderFactory.Setup(factory => factory.Create(It.IsAny<Dictionary<string, string>>())).Returns(lookupProcessor.Object);
        var lookups = _mockBinderRepo.SetupSequence(repo => repo.FindAsync(CollectionNameConstants.BINDERS, It.IsAny<FilterDefinition<Binder>>(),
            It.IsAny<FindOptions>(), It.IsAny<int?>(), It.IsAny<int?>()));
        foreach (var binder in binders)
            lookups.ReturnsAsync(new List<Binder> { binder });
    }

    private Mock<IBinderProcessor> SetupBundleProcessor(Binder binder, OperationResult result)
    {
        var processor = new Mock<IBinderProcessor>();
        processor.SetupGet(value => value.Binder).Returns(_mapper.Map<BinderDto>(binder));
        processor.Setup(value => value.ProcessAsync()).ReturnsAsync(result);
        _mockBinderFactory.Setup(factory => factory.Create(It.Is<BinderDto>(dto => dto.Id == binder.Id))).Returns(processor.Object);
        return processor;
    }

    private List<Binder> CreateSampleBinders(int count, bool includeJudgeId = false)
    {
        var binders = new List<Binder>();
        for (int i = 0; i < count; i++)
        {
            var binder = new Binder
            {
                Id = _faker.Random.AlphaNumeric(24),
                Labels = new Dictionary<string, string>
                {
                    { LabelConstants.PHYSICAL_FILE_ID, _faker.Random.AlphaNumeric(10) },
                    { LabelConstants.COURT_CLASS_CD, _faker.PickRandom("C", "F", "L", "M", "A", "Y", "T") }
                },
                Documents =
                [
                    new() { DocumentId = _faker.Random.AlphaNumeric(10), Order = 0 }
                ],
                Upd_Dtm = DateTime.UtcNow.AddDays(-_faker.Random.Int(1, 30))
            };

            if (includeJudgeId)
            {
                binder.Labels[LabelConstants.JUDGE_ID] = _faker.Random.AlphaNumeric(8);
            }

            binders.Add(binder);
        }
        return binders;
    }

    #endregion
}
