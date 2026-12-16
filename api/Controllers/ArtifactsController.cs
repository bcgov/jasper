using System.Linq;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Scv.Api.Infrastructure.Authorization;
using Scv.Api.Infrastructure.Validation;
using Scv.Api.Services;
using Scv.Models.UserArtifacts;

namespace Scv.Api.Controllers;

[Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
[Route("api/artifacts")]
[ApiController]
public class ArtifactsController(
    IUserArtifactService artifactService,
    IValidator<NoteDto> noteValidator,
    IValidator<AnnotationDto> annotationValidator,
    IValidator<SearchArtifactsCriteria> searchCriteriaValidator) : ControllerBase
{
    private readonly IUserArtifactService _artifactService = artifactService;
    private readonly IValidator<NoteDto> _noteValidator = noteValidator;
    private readonly IValidator<AnnotationDto> _annotationValidator = annotationValidator;
    private readonly IValidator<SearchArtifactsCriteria> _searchCriteriaValidator = searchCriteriaValidator;

    [HttpPost]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(UserArtifactDto dto)
    {
        if (dto == null)
        {
            return BadRequest("Request body is required.");
        }

        var basicValidation = await ValidateBasicAsync(dto);
        if (!basicValidation.IsValid)
        {
            return BadRequest(basicValidation.Errors.Select(e => e.ErrorMessage));
        }

        var businessRulesValidation = await _artifactService.ValidateAsync(dto);
        if (!businessRulesValidation.Succeeded)
        {
            return BadRequest(new { error = businessRulesValidation.Errors });
        }

        var result = await _artifactService.AddAsync(dto);
        if (!result.Succeeded)
        {
            return BadRequest(new { error = result.Errors });
        }

        return CreatedAtAction(nameof(GetById), new { id = result.Payload.Id }, result.Payload);
    }

    [HttpGet("{id}")]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById([ObjectId] string id, [FromQuery] bool includeDeleted = false)
    {
        var dto = await _artifactService.GetByIdAsync(id, includeDeleted);
        if (dto == null)
        {
            return NotFound();
        }

        return Ok(dto);
    }

    [HttpPut("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Update([ObjectId] string id, UserArtifactDto dto)
    {
        if (dto == null)
        {
            return BadRequest("Request body is required.");
        }

        var basicValidation = await ValidateBasicAsync(dto, id);
        if (!basicValidation.IsValid)
        {
            return BadRequest(basicValidation.Errors.Select(e => e.ErrorMessage));
        }

        var businessRulesValidation = await _artifactService.ValidateAsync(dto, true);
        if (!businessRulesValidation.Succeeded)
        {
            return BadRequest(new { error = businessRulesValidation.Errors });
        }

        var result = await _artifactService.UpdateAsync(dto);
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Contains("not found"))
                ? NotFound(new { error = result.Errors })
                : StatusCode(StatusCodes.Status500InternalServerError, new { error = result.Errors });
        }

        return Ok(result.Payload);
    }

    [HttpPut]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Upsert(UserArtifactDto dto)
    {
        if (dto == null)
        {
            return BadRequest("Request body is required.");
        }

        var isExistingNote = dto is NoteDto && !string.IsNullOrWhiteSpace(dto.Id);
        var basicValidation = await ValidateBasicAsync(
            dto,
            isExistingNote ? dto.Id : null);
        if (!basicValidation.IsValid)
        {
            return BadRequest(basicValidation.Errors.Select(e => e.ErrorMessage));
        }

        var businessRulesValidation = await _artifactService.ValidateAsync(dto, isExistingNote);
        if (!businessRulesValidation.Succeeded)
        {
            return BadRequest(new { error = businessRulesValidation.Errors });
        }

        var result = await _artifactService.UpsertAsync(dto);
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Contains("not found"))
                ? NotFound(new { error = result.Errors })
                : StatusCode(StatusCodes.Status500InternalServerError, new { error = result.Errors });
        }

        return Ok(result.Payload);
    }

    [HttpDelete("{id}")]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete([ObjectId] string id)
    {
        var result = await _artifactService.DeleteAsync(id);
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Contains("not found"))
                ? NotFound(new { error = result.Errors })
                : BadRequest(new { error = result.Errors });
        }

        return NoContent();
    }

    [HttpPost]
    [Route("search")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Search(SearchArtifactsCriteria criteria)
    {
        if (criteria == null)
        {
            return BadRequest("Request body is required.");
        }

        var validation = await _searchCriteriaValidator.ValidateAsync(criteria);
        if (!validation.IsValid)
        {
            return BadRequest(validation.Errors.Select(e => e.ErrorMessage));
        }

        var result = await _artifactService.SearchAsync(criteria);
        if (!result.Succeeded)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = result.Errors });
        }

        return Ok(result.Payload);
    }

    #region Private Methods

    private async Task<FluentValidation.Results.ValidationResult> ValidateBasicAsync(UserArtifactDto dto, string routeId = null)
    {
        var isEdit = routeId != null;

        switch (dto)
        {
            case NoteDto note:
                return await _noteValidator.ValidateAsync(BuildContext(note, routeId, isEdit));
            case AnnotationDto annotation:
                return await _annotationValidator.ValidateAsync(BuildContext(annotation, routeId, isEdit));
            default:
                var result = new FluentValidation.Results.ValidationResult();
                result.Errors.Add(new FluentValidation.Results.ValidationFailure(
                    nameof(UserArtifactDto.ArtifactType),
                    "Unsupported or missing artifact type."));
                return result;
        }
    }

    private static ValidationContext<TDto> BuildContext<TDto>(TDto dto, string routeId, bool isEdit)
        where TDto : UserArtifactDto
    {
        return new ValidationContext<TDto>(dto)
        {
            RootContextData =
            {
                ["RouteId"] = routeId,
                ["IsEdit"] = isEdit
            }
        };
    }

    #endregion
}
