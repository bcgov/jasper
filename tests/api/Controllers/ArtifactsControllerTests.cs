using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Scv.Api.Controllers;
using Scv.Api.Services;
using Scv.Core.Infrastructure;
using Scv.Models.UserArtifacts;
using Xunit;

namespace tests.api.Controllers;

public class ArtifactsControllerTests
{
    private readonly Mock<IUserArtifactService> _mockService = new();
    private readonly Mock<IValidator<NoteDto>> _mockNoteValidator = new();
    private readonly Mock<IValidator<AnnotationDto>> _mockAnnotationValidator = new();
    private readonly Mock<IValidator<SearchArtifactsCriteria>> _mockSearchValidator = new();
    private readonly ArtifactsController _controller;

    public ArtifactsControllerTests()
    {
        _controller = new ArtifactsController(
            _mockService.Object,
            _mockNoteValidator.Object,
            _mockAnnotationValidator.Object,
            _mockSearchValidator.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private static SearchArtifactsCriteria GetMockCriteria() => new()
    {
        ArtifactType = ArtifactType.Note,
        LabelMatches = new Dictionary<string, string> { ["caseId"] = "123" }
    };

    private const string ValidId = "507f1f77bcf86cd799439011";

    private static NoteDto GetMockNote(string id = null) => new() { Id = id, Content = "note" };

    private static AnnotationDto GetMockAnnotation(string id = null) => new()
    {
        Id = id,
        DocumentKey = "civil-document:file-1:doc1",
        DocumentId = "doc1"
    };

    private static ValidationResult Invalid(string message) => new([new ValidationFailure("Prop", message)]);

    private void SetupNoteValidation(ValidationResult result) =>
        _mockNoteValidator.Setup(v => v.ValidateAsync(It.IsAny<IValidationContext>(), default)).ReturnsAsync(result);

    private void SetupAnnotationValidation(ValidationResult result) =>
        _mockAnnotationValidator.Setup(v => v.ValidateAsync(It.IsAny<IValidationContext>(), default)).ReturnsAsync(result);

    private void SetupBusinessRules(UserArtifactDto dto, bool isEdit, OperationResult<UserArtifactDto> result) =>
        _mockService.Setup(s => s.ValidateAsync(dto, isEdit)).ReturnsAsync(result);

    #region Create

    [Fact]
    public async Task Create_WhenDtoIsNull_ReturnsBadRequest()
    {
        var result = await _controller.Create(null);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal("Request body is required.", badRequest.Value);
    }

    [Fact]
    public async Task Create_WhenNoteBasicValidationFails_ReturnsBadRequestWithErrors()
    {
        SetupNoteValidation(Invalid("Note content is required."));

        var result = await _controller.Create(GetMockNote());

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(["Note content is required."], Assert.IsAssignableFrom<IEnumerable<string>>(badRequest.Value));
        _mockService.Verify(s => s.AddAsync(It.IsAny<UserArtifactDto>()), Times.Never);
    }

    [Fact]
    public async Task Create_WhenAnnotationBasicValidationFails_ReturnsBadRequestWithErrors()
    {
        SetupAnnotationValidation(Invalid("DocumentId is required."));

        var result = await _controller.Create(GetMockAnnotation());

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(["DocumentId is required."], Assert.IsAssignableFrom<IEnumerable<string>>(badRequest.Value));
        _mockService.Verify(s => s.AddAsync(It.IsAny<UserArtifactDto>()), Times.Never);
    }

    [Fact]
    public async Task Create_WhenBusinessRulesFail_ReturnsBadRequest()
    {
        var dto = GetMockNote();
        SetupNoteValidation(new ValidationResult());
        SetupBusinessRules(dto, false, OperationResult<UserArtifactDto>.Failure("rule failed"));

        var result = await _controller.Create(dto);

        Assert.IsType<BadRequestObjectResult>(result);
        _mockService.Verify(s => s.AddAsync(It.IsAny<UserArtifactDto>()), Times.Never);
    }

    [Fact]
    public async Task Create_WhenAddFails_ReturnsBadRequest()
    {
        var dto = GetMockNote();
        SetupNoteValidation(new ValidationResult());
        SetupBusinessRules(dto, false, OperationResult<UserArtifactDto>.Success(dto));
        _mockService.Setup(s => s.AddAsync(dto)).ReturnsAsync(OperationResult<UserArtifactDto>.Failure("add failed"));

        var result = await _controller.Create(dto);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Create_WhenValid_ReturnsCreatedAtGetById()
    {
        var dto = GetMockNote();
        var created = GetMockNote(ValidId);
        SetupNoteValidation(new ValidationResult());
        SetupBusinessRules(dto, false, OperationResult<UserArtifactDto>.Success(dto));
        _mockService.Setup(s => s.AddAsync(dto)).ReturnsAsync(OperationResult<UserArtifactDto>.Success(created));

        var result = await _controller.Create(dto);

        var createdResult = Assert.IsType<CreatedAtActionResult>(result);
        Assert.Equal(nameof(ArtifactsController.GetById), createdResult.ActionName);
        Assert.Equal(ValidId, createdResult.RouteValues["id"]);
        Assert.Same(created, createdResult.Value);
    }

    #endregion

    #region GetById

    [Fact]
    public async Task GetById_WhenNotFound_ReturnsNotFound()
    {
        _mockService.Setup(s => s.GetByIdAsync(ValidId, false)).ReturnsAsync((UserArtifactDto)null);

        var result = await _controller.GetById(ValidId);

        Assert.IsType<NotFoundResult>(result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetById_WhenFound_ReturnsOk(bool includeDeleted)
    {
        var dto = GetMockNote(ValidId);
        _mockService.Setup(s => s.GetByIdAsync(ValidId, includeDeleted)).ReturnsAsync(dto);

        var result = await _controller.GetById(ValidId, includeDeleted);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(dto, ok.Value);
    }

    #endregion

    #region Update

    [Fact]
    public async Task Update_WhenDtoIsNull_ReturnsBadRequest()
    {
        var result = await _controller.Update(ValidId, null);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal("Request body is required.", badRequest.Value);
    }

    [Fact]
    public async Task Update_WhenBasicValidationFails_ReturnsBadRequestWithErrors()
    {
        SetupNoteValidation(Invalid("Note content is required."));

        var result = await _controller.Update(ValidId, GetMockNote(ValidId));

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(["Note content is required."], Assert.IsAssignableFrom<IEnumerable<string>>(badRequest.Value));
        _mockService.Verify(s => s.UpdateAsync(It.IsAny<UserArtifactDto>()), Times.Never);
    }

    [Fact]
    public async Task Update_PassesRouteIdAndEditFlagToValidator()
    {
        IValidationContext captured = null;
        _mockNoteValidator
            .Setup(v => v.ValidateAsync(It.IsAny<IValidationContext>(), default))
            .Callback<IValidationContext, System.Threading.CancellationToken>((c, _) => captured = c)
            .ReturnsAsync(Invalid("stop"));

        await _controller.Update(ValidId, GetMockNote(ValidId));

        Assert.NotNull(captured);
        Assert.Equal(ValidId, captured.RootContextData["RouteId"]);
    }

    [Fact]
    public async Task Update_WhenBusinessRulesFail_ReturnsBadRequest()
    {
        var dto = GetMockNote(ValidId);
        SetupNoteValidation(new ValidationResult());
        SetupBusinessRules(dto, true, OperationResult<UserArtifactDto>.Failure("rule failed"));

        var result = await _controller.Update(ValidId, dto);

        Assert.IsType<BadRequestObjectResult>(result);
        _mockService.Verify(s => s.UpdateAsync(It.IsAny<UserArtifactDto>()), Times.Never);
    }

    [Fact]
    public async Task Update_WhenArtifactNotFound_ReturnsNotFound()
    {
        var dto = GetMockNote(ValidId);
        SetupNoteValidation(new ValidationResult());
        SetupBusinessRules(dto, true, OperationResult<UserArtifactDto>.Success(dto));
        _mockService.Setup(s => s.UpdateAsync(dto)).ReturnsAsync(OperationResult<UserArtifactDto>.Failure("Artifact not found."));

        var result = await _controller.Update(ValidId, dto);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task Update_WhenUpdateFails_ReturnsInternalServerError()
    {
        var dto = GetMockNote(ValidId);
        SetupNoteValidation(new ValidationResult());
        SetupBusinessRules(dto, true, OperationResult<UserArtifactDto>.Success(dto));
        _mockService.Setup(s => s.UpdateAsync(dto)).ReturnsAsync(OperationResult<UserArtifactDto>.Failure("db error"));

        var result = await _controller.Update(ValidId, dto);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status500InternalServerError, objectResult.StatusCode);
    }

    [Fact]
    public async Task Update_WhenValid_ReturnsOkWithPayload()
    {
        var dto = GetMockNote(ValidId);
        var updated = GetMockNote(ValidId);
        SetupNoteValidation(new ValidationResult());
        SetupBusinessRules(dto, true, OperationResult<UserArtifactDto>.Success(dto));
        _mockService.Setup(s => s.UpdateAsync(dto)).ReturnsAsync(OperationResult<UserArtifactDto>.Success(updated));

        var result = await _controller.Update(ValidId, dto);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(updated, ok.Value);
    }

    #endregion

    #region Upsert

    [Fact]
    public async Task Upsert_WhenDtoIsNull_ReturnsBadRequest()
    {
        var result = await _controller.Upsert(null);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal("Request body is required.", badRequest.Value);
    }

    [Fact]
    public async Task Upsert_NewNote_ValidatesAsCreateAndReturnsOk()
    {
        var dto = GetMockNote();
        SetupNoteValidation(new ValidationResult());
        SetupBusinessRules(dto, false, OperationResult<UserArtifactDto>.Success(dto));
        _mockService.Setup(s => s.UpsertAsync(dto))
            .ReturnsAsync(OperationResult<UserArtifactDto>.Success(dto));

        var result = await _controller.Upsert(dto);

        Assert.IsType<OkObjectResult>(result);
        _mockService.Verify(s => s.ValidateAsync(dto, false), Times.Once);
        _mockService.Verify(s => s.UpsertAsync(dto), Times.Once);
    }

    [Fact]
    public async Task Upsert_ExistingNote_ValidatesAsEditAndReturnsOk()
    {
        var dto = GetMockNote(ValidId);
        SetupNoteValidation(new ValidationResult());
        SetupBusinessRules(dto, true, OperationResult<UserArtifactDto>.Success(dto));
        _mockService.Setup(s => s.UpsertAsync(dto))
            .ReturnsAsync(OperationResult<UserArtifactDto>.Success(dto));

        var result = await _controller.Upsert(dto);

        Assert.IsType<OkObjectResult>(result);
        _mockService.Verify(s => s.ValidateAsync(dto, true), Times.Once);
    }

    [Fact]
    public async Task Upsert_Annotation_UsesDocumentIdentityInsteadOfArtifactId()
    {
        var dto = GetMockAnnotation();
        SetupAnnotationValidation(new ValidationResult());
        SetupBusinessRules(dto, false, OperationResult<UserArtifactDto>.Success(dto));
        _mockService.Setup(s => s.UpsertAsync(dto))
            .ReturnsAsync(OperationResult<UserArtifactDto>.Success(dto));

        var result = await _controller.Upsert(dto);

        Assert.IsType<OkObjectResult>(result);
        _mockService.Verify(s => s.ValidateAsync(dto, false), Times.Once);
        _mockService.Verify(s => s.UpsertAsync(dto), Times.Once);
    }

    [Fact]
    public async Task Upsert_WhenPersistenceFails_ReturnsInternalServerError()
    {
        var dto = GetMockAnnotation();
        SetupAnnotationValidation(new ValidationResult());
        SetupBusinessRules(dto, false, OperationResult<UserArtifactDto>.Success(dto));
        _mockService.Setup(s => s.UpsertAsync(dto))
            .ReturnsAsync(OperationResult<UserArtifactDto>.Failure("upsert failed"));

        var result = await _controller.Upsert(dto);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status500InternalServerError, objectResult.StatusCode);
    }

    #endregion

    #region Delete

    [Fact]
    public async Task Delete_WhenServiceFails_ReturnsBadRequest()
    {
        _mockService.Setup(s => s.DeleteAsync(ValidId)).ReturnsAsync(OperationResult.Failure("delete failed"));

        var result = await _controller.Delete(ValidId);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Delete_WhenSuccessful_ReturnsNoContent()
    {
        _mockService.Setup(s => s.DeleteAsync(ValidId)).ReturnsAsync(OperationResult.Success());

        var result = await _controller.Delete(ValidId);

        Assert.IsType<NoContentResult>(result);
    }

    #endregion

    #region Search

    [Fact]
    public async Task Search_WhenCriteriaIsNull_ReturnsBadRequest()
    {
        var result = await _controller.Search(null);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal("Request body is required.", badRequest.Value);
        _mockSearchValidator.Verify(v => v.ValidateAsync(It.IsAny<SearchArtifactsCriteria>(), default), Times.Never);
        _mockService.Verify(s => s.SearchAsync(It.IsAny<SearchArtifactsCriteria>()), Times.Never);
    }

    [Fact]
    public async Task Search_WhenValidationFails_ReturnsBadRequestWithErrors()
    {
        var criteria = GetMockCriteria();
        _mockSearchValidator
            .Setup(v => v.ValidateAsync(criteria, default))
            .ReturnsAsync(new ValidationResult([
                new ValidationFailure(nameof(SearchArtifactsCriteria.ArtifactType), "ArtifactType is required."),
                new ValidationFailure(nameof(SearchArtifactsCriteria.LabelMatches), "LabelMatches must not be empty.")
            ]));

        var result = await _controller.Search(criteria);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        var errors = Assert.IsAssignableFrom<IEnumerable<string>>(badRequest.Value).ToList();
        Assert.Equal(["ArtifactType is required.", "LabelMatches must not be empty."], errors);
        _mockService.Verify(s => s.SearchAsync(It.IsAny<SearchArtifactsCriteria>()), Times.Never);
    }

    [Fact]
    public async Task Search_WhenServiceFails_ReturnsInternalServerError()
    {
        var criteria = GetMockCriteria();
        _mockSearchValidator
            .Setup(v => v.ValidateAsync(criteria, default))
            .ReturnsAsync(new ValidationResult());
        _mockService
            .Setup(s => s.SearchAsync(criteria))
            .ReturnsAsync(OperationResult<IEnumerable<UserArtifactDto>>.Failure("search failed"));

        var result = await _controller.Search(criteria);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status500InternalServerError, objectResult.StatusCode);
    }

    [Fact]
    public async Task Search_WhenValid_ReturnsOkWithPayload()
    {
        var criteria = GetMockCriteria();
        IEnumerable<UserArtifactDto> payload = [new NoteDto { Content = "note" }];
        _mockSearchValidator
            .Setup(v => v.ValidateAsync(criteria, default))
            .ReturnsAsync(new ValidationResult());
        _mockService
            .Setup(s => s.SearchAsync(criteria))
            .ReturnsAsync(OperationResult<IEnumerable<UserArtifactDto>>.Success(payload));

        var result = await _controller.Search(criteria);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(payload, ok.Value);
        _mockService.Verify(s => s.SearchAsync(criteria), Times.Once);
    }

    #endregion
}
