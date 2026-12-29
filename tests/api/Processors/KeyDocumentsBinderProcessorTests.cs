using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using FluentValidation;
using JCCommon.Clients.FileServices;
using Mapster;
using MapsterMapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Scv.Api.Infrastructure.Mappings;
using Scv.Api.Processors;
using Scv.Api.Services.Files;
using Scv.Core.Helpers.Extensions;
using Scv.Db.Contants;
using Scv.Models;
using Scv.Models.Criminal.Detail;
using Scv.Models.Document;
using tests.api.Fixtures;
using Xunit;

namespace tests.api.Processors;

public class KeyDocumentsBinderProcessorTests
{
    private readonly ClaimsPrincipal _mockUser;
    private readonly Mock<IValidator<BinderDto>> _mockValidator;

    public KeyDocumentsBinderProcessorTests()
    {
        var identity = new ClaimsIdentity([], "HELLO");
        _mockUser = new ClaimsPrincipal(identity);
        _mockValidator = new Mock<IValidator<BinderDto>>();

        _mockValidator
            .Setup(v => v.ValidateAsync(It.IsAny<ValidationContext<BinderDto>>(), default))
            .ReturnsAsync(new FluentValidation.Results.ValidationResult());
    }

    [Fact(Skip = "Will fix after the core implementation has been approved.")]
    public void PreProcessAsync_Should_Not_Clear_Labels()
    {
        var processor = new KeyDocumentsBinderProcessor(
            null,
            _mockUser,
            _mockValidator.Object,
            new BinderDto
            {
                Labels = new Dictionary<string, string>
                {
                    { "TEST_KEY", "TEST_VALUE" }
                }
            },
            null, null, null, null);

        Assert.Single(processor.Binder.Labels);
    }

    [Fact(Skip = "Will fix after the core implementation has been approved.")]
    public async Task ValidateAsync_Should_Return_Error_When_Required_Labels_Are_Missing()
    {

        var processor = new KeyDocumentsBinderProcessor(
            null,
            _mockUser,
            _mockValidator.Object,
            new BinderDto
            {
                Labels = new Dictionary<string, string>
                {
                    { "TEST_KEY", "TEST_VALUE" }
                }
            },
            null, null, null, null);
        var result = await processor.ValidateAsync();

        Assert.False(result.Succeeded);
        Assert.Contains($"Missing label: {LabelConstants.PARTICIPANT_ID}", result.Errors);
        Assert.Contains($"Missing label: {LabelConstants.COURT_CLASS_CD}", result.Errors);
        Assert.Contains($"Missing label: {LabelConstants.APPEARANCE_ID}", result.Errors);
        Assert.Contains($"Missing label: {LabelConstants.PHYSICAL_FILE_ID}", result.Errors);
    }

    [Fact(Skip = "Will fix after the core implementation has been approved.")]
    public async Task ValidateAsync_Should_Return_Successful_When_Required_Fields_Are_There()
    {
        _mockValidator
            .Setup(v => v.ValidateAsync(It.IsAny<ValidationContext<BinderDto>>(), default))
            .ReturnsAsync(new FluentValidation.Results.ValidationResult());

        var processor = new KeyDocumentsBinderProcessor(
            null,
            _mockUser,
            _mockValidator.Object,
            new BinderDto
            {
                Labels = new Dictionary<string, string>
                {
                    { LabelConstants.PARTICIPANT_ID, "" },
                    { LabelConstants.COURT_CLASS_CD, "" },
                    { LabelConstants.APPEARANCE_ID, "" },
                    { LabelConstants.PHYSICAL_FILE_ID, "" }
                }
            },
            null, null, null, null);
        var result = await processor.ValidateAsync();

        Assert.True(result.Succeeded);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessAsync_NewOrStaleBinder_SelectsDocumentsFromMatchingParticipant(bool existing)
    {
        using var fixture = new FilesServiceFixture();
        var binder = CreateBinder(existing);
        var accusedFile = SetupAccusedFile(fixture, binder, "P");
        CriminalDocument[] documents =
        [
            new() { ImageId = "initiating", Category = DocumentCategories.INITIATING },
            new() { ImageId = "older-bail", Category = DocumentCategories.BAIL, IssueDate = "2025-01-01" },
            new() { ImageId = "report", Category = DocumentCategories.REPORT },
            new() { ImageId = "newer-bail", Category = DocumentCategories.BAIL, IssueDate = "2025-02-01" },
            new() { ImageId = "excluded", Category = DocumentCategories.ORDERS }
        ];
        fixture.MockDocumentConverter.Setup(c => c.GetCriminalDocuments(accusedFile)).ReturnsAsync(documents);
        var config = new TypeAdapterConfig();
        config.Apply(new BinderMapping());

        var result = await CreateProcessor(fixture, binder, new Mapper(config)).ProcessAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { "report", "initiating", "newer-bail" }, binder.Documents.Select(d => d.DocumentId));
        Assert.Equal("2", binder.Labels[LabelConstants.PROF_SEQ_NUMBER]);
        Assert.Equal("P", binder.Labels[LabelConstants.COURT_LEVEL_CD]);
    }

    [Fact]
    public async Task ProcessAsync_StaleBinderWithNoMatchingAccusedFile_RefreshesToEmptyDocuments()
    {
        using var fixture = new FilesServiceFixture();
        var binder = CreateBinder(existing: true);
        var fileId = binder.Labels[LabelConstants.PHYSICAL_FILE_ID];
        fixture.MockFileServicesClient.Setup(c => c.FilesCriminalFilecontentAsync(
            fixture.Principal.AgencyCode(), fixture.Principal.ParticipantId(), "SCV", null, null, null, null, fileId))
            .ReturnsAsync(new CriminalFileContent
            {
                AccusedFile = [new CfcAccusedFile { MdocJustinNo = fileId, PartId = "other", CourtLevelCd = "P" }]
            });
        var processor = CreateProcessor(fixture, binder, Mock.Of<IMapper>());

        var result = await processor.ProcessAsync();

        Assert.True(result.Succeeded);
        Assert.Empty(binder.Documents);
        fixture.MockDocumentConverter.Verify(c => c.GetCriminalDocuments(It.IsAny<CfcAccusedFile>()), Times.Never);
    }

    [Theory]
    [InlineData("P")]
    [InlineData("S")]
    public async Task ProcessAsync_FreshBinder_AuthorizesWithoutRefreshing(string courtLevel)
    {
        using var fixture = new FilesServiceFixture();
        var binder = CreateBinder(existing: true);
        binder.UpdatedDate = DateTime.MaxValue;
        binder.Labels[LabelConstants.COURT_LEVEL_CD] = "P";
        var originalDocuments = binder.Documents;
        SetupAccusedFile(fixture, binder, courtLevel);
        var processor = CreateProcessor(fixture, binder, Mock.Of<IMapper>());

        if (courtLevel == "S")
            await Assert.ThrowsAsync<CourtFileDeniedException>(() => processor.ProcessAsync());
        else
            Assert.True((await processor.ProcessAsync()).Succeeded);

        Assert.Same(originalDocuments, binder.Documents);
        fixture.MockDocumentConverter.Verify(c => c.GetCriminalDocuments(It.IsAny<CfcAccusedFile>()), Times.Never);
    }

    private static BinderDto CreateBinder(bool existing) => new()
    {
        Id = existing ? "507f1f77bcf86cd799439011" : null,
        UpdatedDate = DateTime.UnixEpoch,
        Labels = new Dictionary<string, string>
        {
            [LabelConstants.PHYSICAL_FILE_ID] = "100",
            [LabelConstants.PARTICIPANT_ID] = "part-1",
            [LabelConstants.COURT_CLASS_CD] = "A",
            [LabelConstants.APPEARANCE_ID] = "200"
        },
        Documents = [new BinderDocumentDto { DocumentId = "stored" }]
    };

    private static CfcAccusedFile SetupAccusedFile(FilesServiceFixture fixture, BinderDto binder, string courtLevel)
    {
        var fileId = binder.Labels[LabelConstants.PHYSICAL_FILE_ID];
        var accused = new CfcAccusedFile
        {
            MdocJustinNo = fileId,
            PartId = binder.Labels[LabelConstants.PARTICIPANT_ID],
            ProfSeqNo = "2",
            CourtLevelCd = courtLevel
        };
        fixture.MockFileServicesClient.Setup(c => c.FilesCriminalFilecontentAsync(
            fixture.Principal.AgencyCode(), fixture.Principal.ParticipantId(), "SCV", null, null, null, null, fileId))
            .ReturnsAsync(new CriminalFileContent
            {
                AccusedFile = [new CfcAccusedFile { MdocJustinNo = fileId, PartId = "other" }, accused]
            });
        return accused;
    }

    private KeyDocumentsBinderProcessor CreateProcessor(FilesServiceFixture fixture, BinderDto binder, IMapper mapper)
    {
        fixture.MockConfiguration.Setup(c => c.GetSection("KEY_DOCS_BINDER_REFRESH_HOURS"))
            .Returns(Mock.Of<IConfigurationSection>(s => s.Value == "12"));
        return new KeyDocumentsBinderProcessor(
            fixture.MockFilesService.Object.Criminal, fixture.Principal, _mockValidator.Object, binder,
            NullLogger.Instance, fixture.MockConfiguration.Object, fixture.MockDocumentConverter.Object, mapper);
    }
}
