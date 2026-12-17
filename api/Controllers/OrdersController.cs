using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Scv.Api.Infrastructure.Authorization;
using Scv.Api.Infrastructure.Validation;
using Scv.Api.Models;
using Scv.Api.Processors;
using Scv.Api.Services;
using Scv.Api.Validators.Order;
using Scv.Core.Helpers;
using Scv.Core.Helpers.Extensions;
using Scv.Core.Infrastructure;
using Scv.Db.Models;
using Scv.Models.Order;

namespace Scv.Api.Controllers;

[Route("api/[controller]")]
[ApiController]
public class OrdersController(
    IValidator<OrderRequestDto> orderRequestValidator,
    IValidator<OrderReviewDto> orderReviewValidator,
    IValidator<SupportingDocumentUploadRequest> supportingDocumentUploadRequestValidator,
    IFileUploadProcessor fileUploadProcessor,
    IOrderService orderService) : ControllerBase
{
    private readonly IValidator<OrderRequestDto> _orderRequestValidator = orderRequestValidator;
    private readonly IValidator<OrderReviewDto> _orderReviewValidator = orderReviewValidator;
    private readonly IValidator<SupportingDocumentUploadRequest> _supportingDocumentUploadRequestValidator = supportingDocumentUploadRequestValidator;
    private readonly IFileUploadProcessor _fileUploadProcessor = fileUploadProcessor;
    private readonly IOrderService _orderService = orderService;

    [HttpGet("search")]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [RequiresPermission(permissions: Permission.SEARCH_ORDERS)]
    [ProducesResponseType(typeof(OrderSearchResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<OrderSearchResponse>> SearchOrders(
        [FromQuery] OrderSearchRequest request,
        [FromServices] IValidator<OrderSearchRequest> validator,
        [FromServices] IOrderReportingService reportingService,
        CancellationToken cancellationToken)
    {
        var error = await ValidateSearchRequest(request, validator, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        return Ok(await reportingService.SearchAsync(request, cancellationToken));
    }

    [HttpGet("search/export")]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [RequiresPermission(false, Permission.SEARCH_ORDERS, Permission.EXPORT_ORDERS)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, "text/csv")]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ExportOrders(
        [FromQuery] OrderSearchRequest request,
        [FromServices] IValidator<OrderSearchRequest> validator,
        [FromServices] IOrderReportingService reportingService,
        CancellationToken cancellationToken)
    {
        var error = await ValidateSearchRequest(request, validator, cancellationToken, isExport: true);
        if (error is not null)
        {
            return error;
        }

        var csv = await reportingService.ExportAsync(request, cancellationToken);
        var exportDate = BcTimeZone.Today.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
        return File(csv, "text/csv; charset=utf-8", $"jasper_eorders_export-{exportDate}.csv");
    }

    private async Task<BadRequestObjectResult> ValidateSearchRequest(OrderSearchRequest request,
        IValidator<OrderSearchRequest> validator, CancellationToken cancellationToken, bool isExport = false)
    {
        if (ModelState.Values.Any(value => value.RawValue is string[]
            || value.AttemptedValue is { } supplied && string.IsNullOrWhiteSpace(supplied)))
        {
            return BadRequest(new[] { "Each supplied search parameter must have a single value." });
        }

        // The enum binder can combine comma-separated names into a different defined value.
        var enumParameters = new[] { nameof(request.Status), nameof(request.SubmitStatus), nameof(request.SortField) };
        if (ModelState.Any(entry => entry.Value.AttemptedValue?.Contains(',') == true
            && enumParameters.Contains(entry.Key[(entry.Key.LastIndexOf('.') + 1)..], System.StringComparer.OrdinalIgnoreCase)))
        {
            return BadRequest(new[] { "Supply a single status, submit status or sort field." });
        }

        var context = new ValidationContext<OrderSearchRequest>(request);
        if (isExport)
        {
            context.RootContextData[OrderSearchRequestValidator.ExportContextKey] = true;
        }

        var validation = await validator.ValidateAsync(context, cancellationToken);
        return validation.IsValid ? null : BadRequest(validation.Errors.Select(error => error.ErrorMessage));
    }

    [HttpGet("search/judges")]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [RequiresPermission(permissions: Permission.SEARCH_ORDERS)]
    [ProducesResponseType(typeof(OrderSearchJudgesResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<OrderSearchJudgesResponse>> GetSearchJudges(
        [FromServices] IOrderReportingService reportingService, CancellationToken cancellationToken)
    {
        return Ok(await reportingService.GetSearchJudgesAsync(cancellationToken));
    }

    [HttpGet("admin/{id}")]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [RequiresPermission(permissions: Permission.VIEW_ORDER_ADMIN_DETAILS)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(OrderAdminDetailsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OrderAdminDetailsResponse>> GetOrderAdminDetails(
        [FromRoute, ObjectId] string id,
        [FromServices] IOrderReportingService reportingService,
        CancellationToken cancellationToken)
    {
        var details = await reportingService.GetOrderDetailsAsync(id, cancellationToken);
        if (details is null)
        {
            return NotFound();
        }

        return Ok(details);
    }

    [HttpGet("admin/reassignment/judges")]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [RequiresPermission(permissions: Permission.REASSIGN_ORDERS)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(OrderReassignmentJudge[]), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<OrderReassignmentJudge[]>> GetReassignmentJudges(CancellationToken cancellationToken)
    {
        var result = await _orderService.GetReassignmentJudgesAsync(cancellationToken);
        return result.Succeeded
            ? Ok(result.Payload)
            : StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = result.Errors });
    }

    [HttpPatch("admin/{id}/assignment")]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [RequiresPermission(permissions: Permission.REASSIGN_ORDERS)]
    [ProducesResponseType(typeof(OrderReassignmentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<OrderReassignmentResponse>> ReassignOrder([FromRoute, ObjectId] string id,
        [FromBody] OrderReassignmentRequest request, CancellationToken cancellationToken)
    {
        var result = await _orderService.ReassignOrderAsync(id, request, User.UserId(), cancellationToken);
        if (result.Succeeded)
        {
            return Ok(result.Payload);
        }

        var status = result.Errors.FirstOrDefault() switch
        {
            OrderService.ReassignmentOrderNotFound => StatusCodes.Status404NotFound,
            OrderService.ReassignmentListingUnavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest
        };
        return StatusCode(status, new { error = result.Errors });
    }

    /// <summary>Permanently deletes a JASPER order.</summary>
    [HttpDelete("admin/{id}")]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [RequiresPermission(permissions: Permission.DELETE_ORDERS)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> DeleteAdminOrder([FromRoute, ObjectId] string id,
        [FromServices] ILogger<OrdersController> logger, CancellationToken cancellationToken)
    {
        try
        {
            return await _orderService.DeleteAdminOrderAsync(id, User.UserId(), cancellationToken)
                ? NoContent()
                : NotFound();
        }
        catch (Exception exception) when (exception is DbUpdateException or MongoException
            or TimeoutException or InvalidOperationException)
        {
            logger.LogError(exception, "Unable to delete order {OrderId}.", id.SanitizeForLog());
            return Problem(title: "Unable to delete the order.", statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// Retrieves all orders assigned to the judge.
    /// </summary>
    /// <param name="judgeId">The override judge id.</param>
    /// <returns>List of orders for the judge.</returns>
    [HttpGet]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    public async Task<IActionResult> GetMyOrders(int? judgeId = null)
    {
        var judgeOrders = await _orderService.GetJudgeOrdersAsync(this.User.JudgeId(judgeId));
        return Ok(judgeOrders);
    }

    /// <summary>
    /// Retrieves a specific order by its ID for the judge.
    /// </summary>
    /// <param name="id">The ID of the order.</param>
    /// <param name="judgeId">The override judge id.</param>
    /// <returns>The order details.</returns>
    [HttpGet]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [Route("{id}")]
    public async Task<IActionResult> GetOrder([FromRoute, ObjectId] string id, int? judgeId = null)
    {
        var judgeOrder = await _orderService.GetOrderByIdAsync(id, this.User.JudgeId(judgeId));
        if (judgeOrder == null)
        {
            return NotFound("Order not found.");
        }
        return Ok(judgeOrder);
    }

    /// <summary>
    /// Resubmits the specified package that failed to submit previously.
    /// </summary>
    /// <param name="packageId">The package id.</param>
    /// <param name="judgeId">The override judge id.</param>
    [HttpPost]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [Route("package/{packageId:int}/retry-submit")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [RequiresPermission(permissions: Permission.LOCK_UNLOCK_USERS)]
    public async Task<IActionResult> RetrySubmitOrder([FromRoute] int packageId, int? judgeId = null)
    {
        if (judgeId.HasValue && judgeId.Value != this.User.JudgeId() && !this.User.CanViewOthersSchedule())
        {
            return Forbid("You are not authorized to access this resource.");
        }

        var result = await _orderService.RetrySubmitOrderAsync(packageId, this.User.JudgeId(judgeId));
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Contains("not found"))
                ? NotFound(new { error = result.Errors })
                : BadRequest(new { error = result.Errors });
        }

        return Accepted();
    }

    /// <summary>
    /// Downloads the supporting document data (docx) of the judge's order by package id.
    /// </summary>
    /// <param name="packageId">The package id of the order's referral.</param>
    /// <param name="judgeId">The override judge id.</param>
    [HttpGet]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [Route("package/{packageId:int}/supporting-document")]
    [RequiresPermission(permissions: Permission.LOCK_UNLOCK_USERS)]
    public async Task<IActionResult> GetSupportingDocumentData([FromRoute] int packageId, int? judgeId = null)
    {
        if (judgeId.HasValue && judgeId.Value != this.User.JudgeId() && !this.User.CanViewOthersSchedule())
        {
            return Forbid("You are not authorized to access this resource.");
        }

        var bytes = await _orderService.GetSupportingDocumentByPackageIdAsync(packageId, this.User.JudgeId(judgeId));
        if (bytes == null)
        {
            return NotFound("Supporting document not found.");
        }

        return File(bytes, SupportingDocumentUploadRequest.DocxContentType, $"supporting-document-{packageId}.docx");
    }

    /// <summary>
    /// Overwrites the supporting document data (docx) of the judge's order by package id.
    /// </summary>
    /// <param name="packageId">The package id of the order's referral.</param>
    /// <param name="request">The upload request containing the replacement .docx file.</param>
    /// <param name="judgeId">The override judge id.</param>
    [HttpPut]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [Route("package/{packageId:int}/supporting-document")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [RequiresPermission(permissions: Permission.LOCK_UNLOCK_USERS)]
    public async Task<IActionResult> ReplaceSupportingDocumentData([FromRoute] int packageId, [FromForm] SupportingDocumentUploadRequest request, int? judgeId = null)
    {
        if (judgeId.HasValue && judgeId.Value != this.User.JudgeId() && !this.User.CanViewOthersSchedule())
        {
            return Forbid("You are not authorized to access this resource.");
        }

        var upload = await _fileUploadProcessor.ValidateAndScanAsync(request, _supportingDocumentUploadRequestValidator);
        if (!upload.Succeeded)
        {
            return BadRequest(upload.Errors[0]);
        }

        var result = await _orderService.ReplaceSupportingDocumentByPackageIdAsync(packageId, this.User.JudgeId(judgeId), upload.Payload.Content);
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Contains("not found"))
                ? NotFound(new { error = result.Errors })
                : BadRequest(new { error = result.Errors });
        }

        return NoContent();
    }

    /// <summary>
    /// Create/Update an order to notify that there is a document requiring annotation for a judge. This endpoint is used by external systems to create or update orders.
    /// </summary>
    /// <param name="orderRequestDto">The Order payload (supports snake_case, PascalCase, camelCase and case-insensitive)</param>
    /// <returns>Processed order</returns>
    [HttpPut]
    [Authorize(AuthenticationSchemes = CsoPolicies.AuthenticationScheme, Policy = CsoPolicies.RequireWriteRole)]
    [ProducesResponseType(typeof(OperationResult<OrderDto>), 200)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> UpsertOrder([FromBody] OrderRequestDto orderRequestDto)
    {
        var basicValidation = await _orderRequestValidator.ValidateAsync(orderRequestDto);

        if (!basicValidation.IsValid)
        {
            return UnprocessableEntity(basicValidation.Errors.Select(e => e.ErrorMessage));
        }

        var businessValidation = await _orderService.ValidateOrderRequestAsync(orderRequestDto);
        if (!businessValidation.Succeeded)
        {
            return UnprocessableEntity(new { error = businessValidation.Errors });
        }

        var result = await _orderService.ProcessOrderRequestAsync(orderRequestDto);
        if (!result.Succeeded)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = result.Errors });
        }

        return Ok(result);
    }

    /// <summary>
    /// Partially updates an order's status, signature, comments and document info.
    /// </summary>
    /// <param name="id">The order id</param>
    /// <param name="orderReview">The order review payload</param>
    /// <returns>No content on success</returns>
    [HttpPatch]
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [Route("{id}/review")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> ReviewOrder(
        [FromRoute, ObjectId] string id,
        [FromBody] OrderReviewDto orderReview)
    {
        var basicValidation = await _orderReviewValidator.ValidateAsync(orderReview);
        if (!basicValidation.IsValid)
        {
            return BadRequest(basicValidation.Errors.Select(e => e.ErrorMessage));
        }

        var result = await _orderService.ReviewOrder(id, orderReview);

        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Contains("not found")))
            {
                return NotFound(new { error = result.Errors });
            }

            return result.Errors.Contains(OrderService.OrderAlreadyProcessedMessage)
                ? BadRequest(new { error = result.Errors })
                : StatusCode(StatusCodes.Status500InternalServerError, new { error = result.Errors });
        }

        return NoContent();
    }
}
