using System;
using System.Linq;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using Scv.Api.Infrastructure.Authorization;
using Scv.Api.Infrastructure.Validation;
using Scv.Api.Models;
using Scv.Api.Processors;
using Scv.Api.Services;
using Scv.Core.Helpers.Extensions;
using Scv.Core.Infrastructure;
using Scv.Db.Models;
using Scv.Models.AccessControlManagement;

namespace Scv.Api.Controllers;

[Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
[Route("api/[controller]")]
[ApiController]
public class UsersController(
    IUserService userService,
    IValidator<UserDto> validator,
    IValidator<ReleaseNotesViewedRequestDto> releaseNotesViewedRequestValidator,
    IValidator<FileUploadRequest> fileUploadRequestValidator,
    ILogger<UsersController> logger,
    IFileUploadProcessor fileUploadProcessor
) : AccessControlManagementControllerBase<IUserService, UserDto>(userService, validator)
{
    private readonly IValidator<ReleaseNotesViewedRequestDto> _releaseNotesViewedRequestValidator = releaseNotesViewedRequestValidator;
    private readonly IValidator<FileUploadRequest> _fileUploadRequestValidator = fileUploadRequestValidator;
    private readonly ILogger<UsersController> _logger = logger;
    private readonly IFileUploadProcessor _fileUploadProcessor = fileUploadProcessor;

    /// <summary>
    /// Get all active users
    /// </summary>
    /// <returns>Active users</returns>
    [HttpGet]
    [RequiresPermission(permissions: Permission.LOCK_UNLOCK_USERS)]
    public override Task<IActionResult> GetAll()
    {
        return base.GetAll();
    }

    /// <summary>
    /// Get the user information for the currently logged-in user.
    /// </summary>
    /// <returns>Active users</returns>
    [HttpGet]
    [Route("me")]
    public async Task<IActionResult> GetMyUser()
    {
        var userId = User.UserId();
        _logger.LogInformation("User Id {UserId}, returning their own user information", userId);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return BadRequest("Invalid user. Please contact the JASPER admin.");
        }
        var user = await base.Service.GetByIdWithPermissionsAsync(User.UserId());

        if (user != null)
        {
            return Ok(user);
        }
        return NotFound("Unable to locate JASPER user. Please contact the JASPER admin.");
    }

    /// <summary>
    /// Marks release notes as viewed for the currently logged-in user using the server dt/tm.
    /// </summary>
    [HttpPost]
    [Route("me/release-notes")]
    public async Task<IActionResult> MarkReleaseNotesViewed([FromBody] ReleaseNotesViewedRequestDto request)
    {
        var userId = User.UserId();
        if (string.IsNullOrWhiteSpace(userId))
        {
            return BadRequest("Invalid user. Please contact the JASPER admin.");
        }

        var validationResult = await _releaseNotesViewedRequestValidator.ValidateAsync(request ?? new ReleaseNotesViewedRequestDto());
        if (!validationResult.IsValid)
        {
            return BadRequest(validationResult.Errors.Select(e => e.ErrorMessage).FirstOrDefault());
        }

        var result = await base.Service.MarkReleaseNotesViewedAsync(userId, request?.Version, DateTime.UtcNow);
        if (!result.Succeeded)
        {
            var error = result.Errors.Count > 0 ? result.Errors[0] : null;
            if (!string.IsNullOrEmpty(error) && string.Equals(error, "User not found.", StringComparison.OrdinalIgnoreCase))
            {
                return NotFound(error);
            }

            return BadRequest(result.Errors);
        }

        return NoContent();
    }

    /// <summary>
    /// Allows a new user without authorization to JASPER to request access to the application.
    /// </summary>
    /// <returns>The updated user, or an alreadyAuthorized response if the user already has access.</returns>
    [HttpPut]
    [Route("request-access")]
    public async Task<IActionResult> RequestAccess()
    {
        var userId = User.UserId();
        _logger.LogInformation("User Id {UserId}, requested access", userId);
        if (string.IsNullOrWhiteSpace(userId) || !ObjectId.TryParse(userId, out _))
        {
            return BadRequest("Invalid user. Please contact the JASPER admin.");
        }
        {
            return BadRequest("Invalid user. Please contact the JASPER admin.");
        }

        if (!ObjectId.TryParse(userId, out _))
        {
            return BadRequest("Invalid ID.");
        }

        var userWithRoles = await Service.GetByIdWithPermissionsAsync(userId);
        if (userWithRoles == null)
        {
            return NotFound();
        }

        var hasRoles = userWithRoles.Roles?.Count > 0;
        if (userWithRoles.HasJasperAccess())
        {
            return Ok(new { alreadyAuthorized = true });
        }
        if (!userWithRoles.IsActive && hasRoles)
        {
            return Forbid();
        }
        if (userWithRoles.IsActive && !hasRoles)
        {
            return BadRequest(new[] { "Invalid user. Please contact the JASPER admin." });
        }

        // Use the stored DTO for the update so inherited roles stay assigned to their groups.
        var existingUser = await Service.GetByIdAsync(userId);
        if (existingUser == null)
        {
            return NotFound();
        }

        existingUser.Email = User.Email();
        existingUser.IsPendingRegistration = true;
        return await base.Update(userId, existingUser);
    }

    /// <summary>
    /// Uploads a signature image for the user with the specified ID. The image is scanned for viruses before being stored.
    /// </summary>
    /// <param name="id">The ID of the user.</param>
    /// <param name="request">The file upload request containing the signature image.</param>
    /// <returns>The result of the upload operation.</returns>
    [HttpPost]
    [Route("{id}/signature")]
    [RequiresPermission(permissions: Permission.LOCK_UNLOCK_USERS)]
    public Task<IActionResult> UploadSignature([FromRoute, ObjectId] string id, [FromForm] FileUploadRequest request)
        => UploadImageAsync(request, (file, contentType) => base.Service.UploadSignatureAsync(id, file, contentType));

    /// <summary>
    /// Uploads initials image for the user with the specified ID. The image is scanned for viruses before being stored.
    /// </summary>
    /// <param name="id">The ID of the user.</param>
    /// <param name="request">The file upload request containing the initials image.</param>
    /// <returns>The result of the upload operation.</returns>
    [HttpPost]
    [Route("{id}/initials")]
    [RequiresPermission(permissions: Permission.LOCK_UNLOCK_USERS)]
    public Task<IActionResult> UploadInitials([FromRoute, ObjectId] string id, [FromForm] FileUploadRequest request)
        => UploadImageAsync(request, (file, contentType) => base.Service.UploadInitialsAsync(id, file, contentType));

    /// <summary>
    /// Gets the signature image for the currently logged-in user.
    /// </summary>
    /// <returns>The signature image file.</returns>
    [HttpGet]
    [Route("me/signature")]
    public Task<IActionResult> GetMySignature()
        => GetImageAsync(base.Service.GetSignatureAsync);

    /// <summary>
    /// Gets the initials image for the currently logged-in user.
    /// </summary>
    /// <returns>The initials image file.</returns>
    [HttpGet]
    [Route("me/initials")]
    public Task<IActionResult> GetMyInitials()
        => GetImageAsync(base.Service.GetInitialsAsync);

    private async Task<IActionResult> UploadImageAsync(
        FileUploadRequest request,
        Func<byte[], string, Task<OperationResult>> uploadAsync)
    {
        var upload = await _fileUploadProcessor.ValidateAndScanAsync(request, _fileUploadRequestValidator);
        if (!upload.Succeeded)
        {
            return BadRequest(upload.Errors[0]);
        }

        var result = await uploadAsync(upload.Payload.Content, upload.Payload.ContentType);
        if (!result.Succeeded)
        {
            var error = result.Errors.Count > 0 ? result.Errors[0] : null;
            if (!string.IsNullOrEmpty(error) && string.Equals(error, "User not found.", StringComparison.OrdinalIgnoreCase))
            {
                return NotFound(error);
            }

            return BadRequest(result.Errors);
        }

        return Ok(result);
    }

    private async Task<IActionResult> GetImageAsync(Func<string, int, Task<OperationResult<UserImageDto>>> getAsync)
    {
        var userId = User.UserId();
        if (string.IsNullOrWhiteSpace(userId))
        {
            return BadRequest("Invalid user. Please contact the JASPER admin.");
        }

        var judgeId = User.JudgeId();
        if (judgeId <= 0)
        {
            return BadRequest("Invalid judge. Please contact the JASPER admin.");
        }

        var result = await getAsync(userId, judgeId);
        if (!result.Succeeded)
        {
            var error = result.Errors.Count > 0 ? result.Errors[0] : null;
            return NotFound(error);
        }

        return File(result.Payload.Content, result.Payload.ContentType);
    }
}
