using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using CSOCommon.Clients.JudicialServices;
using CSOCommon.Models;
using Hangfire;
using JCCommon.Clients.FileServices;
using LazyCache;
using MapsterMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Scv.Api.Documents;
using Scv.Api.Documents.Extractors;
using Scv.Api.Jobs;
using Scv.Api.SignalR.Notifications;
using Scv.Core.Helpers.Extensions;
using Scv.Core.Infrastructure;
using Scv.Core.Infrastructure.Authorization;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models.Order;
using CsoApiException = CSOCommon.Clients.JudicialServices.ApiException;

namespace Scv.Api.Services;

internal sealed class DeskOrderExtractionFailure(DeskOrderExtractionError error = DeskOrderExtractionError.Unexpected)
    : OperationResult(false, [Describe(error)])
{
    private static string Describe(DeskOrderExtractionError error)
    {
        var (description, instruction) = error switch
        {
            DeskOrderExtractionError.InvalidWordDocument => (
                "The supporting document is not a valid Word (.docx) document.",
                "Check that the replacement file opens in Word and is saved as .docx."),
            DeskOrderExtractionError.InvalidRequiredSections => (
                "The Word desk order is missing required sections or has them in the wrong order.",
                "Check for Reasons for Rejection, Directions, Terms of Order, and Signature in that sequence."),
            DeskOrderExtractionError.InvalidSignatureMarker => (
                "Could not extract Terms of Order because the signature marker is missing or invalid.",
                "Check that the Insert Signature marker follows Terms of Order."),
            _ => (
                "Could not extract Reasons for Rejection, Directions or Terms of Order from the Word desk order.",
                "Check that the supporting file is a valid .docx and contains these sections in order: "
                    + "Reasons for Rejection, Directions, Terms of Order, then Signature.")
        };

        return $"{description} The order was not sent to CSO. {instruction} Replace the supporting document and retry.";
    }
}

internal sealed class InvalidStructuredOrderReview(params string[] errors) : OperationResult(false, errors)
{
}

internal sealed class StructuredOrderReviewForbidden()
    : OperationResult(false, ["Insufficient permissions to submit a structured Family Desk Order."])
{
}

public interface IOrderService : ICrudService<OrderDto>
{
    Task<OperationResult> ValidateOrderRequestAsync(OrderRequestDto dto);
    Task<OperationResult<OrderDto>> ProcessOrderRequestAsync(OrderRequestDto dto);
    Task<OperationResult> ReviewOrder(string id, OrderReviewDto orderReview);
    Task<IEnumerable<OrderViewDto>> GetJudgeOrdersAsync(int judgeId);
    Task<OperationResult> SubmitOrder(string id);
    Task<OperationResult> RetrySubmitOrderAsync(int packageId, int judgeId);
    Task<OrderViewDto> GetOrderByIdAsync(string id, int judgeId);
    Task<byte[]> GetSupportingDocumentByPackageIdAsync(int packageId, int judgeId);
    Task<OperationResult> ReplaceSupportingDocumentByPackageIdAsync(int packageId, int judgeId, byte[] data);
}

public class OrderService : CrudServiceBase<IRepositoryBase<Order>, Order, OrderDto>, IOrderService
{
    private const string OrderNotFoundMessage = "Order not found";

    public const string OrderAlreadyProcessedMessage = "Order has already been processed.";

    private readonly ICourtFileService _courtFileService;
    private readonly IJudgeService _judgeService;
    private readonly IBackgroundJobClient _backgroundJobClient;
    private readonly string _requestAgencyIdentifierId;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IJudicialServicesClient _judicialClient;
    private readonly IDeskOrderDetailsExtractor _deskOrderDetailsExtractor;
    private readonly ICsoTextSanitizer _csoTextSanitizer;
    private readonly IAntiVirusService _antiVirusService;
    private readonly OrderSubmittedAckNotification _orderSubmittedAck;
    private readonly IPdfPageEditor _pdfPageEditor;
    private readonly IAuthorizationService _authorizationService;

    public override string CacheName => "GetOrdersAsync";

    public OrderService(
        IAppCache cache,
        IMapper mapper,
        ILogger<OrderService> logger,
        IRepositoryBase<Order> orderRepo,
        ICourtFileService courtFileService,
        IConfiguration configuration,
        IJudgeService judgeService,
        IBackgroundJobClient backgroundJobClient,
        IHttpContextAccessor httpContextAccessor,
        IJudicialServicesClient judicialClient,
        IDeskOrderDetailsExtractor deskOrderDetailsExtractor,
        ICsoTextSanitizer csoTextSanitizer,
        IAntiVirusService antiVirusService,
        OrderSubmittedAckNotification orderSubmittedAck,
        IPdfPageEditor pdfPageEditor,
        IAuthorizationService authorizationService
    ) : base(
            cache,
            mapper,
            logger,
            orderRepo)
    {
        _judgeService = judgeService;
        _courtFileService = courtFileService;
        _backgroundJobClient = backgroundJobClient;

        _requestAgencyIdentifierId = configuration.GetNonEmptyValue("Request:AgencyIdentifierId");
        _httpContextAccessor = httpContextAccessor;
        _judicialClient = judicialClient;
        _deskOrderDetailsExtractor = deskOrderDetailsExtractor;
        _csoTextSanitizer = csoTextSanitizer;
        _antiVirusService = antiVirusService;
        _orderSubmittedAck = orderSubmittedAck;
        _pdfPageEditor = pdfPageEditor;
        _authorizationService = authorizationService;
    }

    public async Task<OperationResult> ValidateOrderRequestAsync(OrderRequestDto dto)
    {
        var errors = new List<string>();

        // Validate file existence based on court class
        var fileResult = await _courtFileService.ValidateFileExistsAsync(dto.CourtClassCd, dto.PhysicalFileId.ToString());
        errors.AddRange(fileResult.Errors);

        // Validate judge existence
        var judges = await _judgeService.GetJudges();
        if (!judges.Any(j => j.ParticipantId.Equals(dto.Referral.SentToPartId)))
        {
            errors.Add($"Judge with id: {dto.Referral.SentToPartId} is not found.");
        }

        // More business rules validation will be added here in the future

        return errors.Count > 0
            ? OperationResult.Failure([.. errors])
            : OperationResult.Success();
    }

    public async Task<OperationResult<OrderDto>> ProcessOrderRequestAsync(OrderRequestDto dto)
    {
        try
        {
            // Determine if the order already exists. If it is, this is an edit request. Otherwise, create a new one.
            var fileId = dto.PhysicalFileId;
            var existingOrders = await this.Repo
                .FindAsync(o => o.OrderRequest.PhysicalFileId == fileId
                    && o.OrderRequest.Referral.SentToPartId.Equals(dto.Referral.SentToPartId)
                    && o.OrderRequest.Referral.ReferredDocumentId == dto.Referral.ReferredDocumentId);

            var existingOrder = existingOrders?.FirstOrDefault();
            OrderDto orderDto;

            if (existingOrder != null)
            {
                if (existingOrder.Status != OrderStatus.Pending)
                {
                    return OperationResult<OrderDto>.Failure("There's an already existing order that has been processed.");
                }

                this.Logger.LogInformation("Updating existing order's request for fileId: {FileId}, sentToPartId: {SentToPartId}, referredDocumentId: {ReferredDocumentId} ",
                    fileId, dto.Referral.SentToPartId, dto.Referral.ReferredDocumentId);

                orderDto = this.Mapper.Map<OrderDto>(existingOrder);

                // Update the existing order's request
                orderDto.Id = existingOrder.Id;
                orderDto.OrderRequest = dto;
            }
            else
            {
                this.Logger.LogInformation("Creating new order for fileId: {FileId}, sentToPartId: {SentToPartId}, referredDocumentId: {ReferredDocumentId} ",
                    fileId, dto.Referral.SentToPartId, dto.Referral.ReferredDocumentId);

                orderDto = new OrderDto
                {
                    OrderRequest = dto,
                    Status = OrderStatus.Pending,
                    SubmitStatus = SubmitStatus.Pending,
                    SubmitAttempts = 0,
                };
            }

            // Populate other Order fields like StyleOfCause and JudgeId that is not part of the request.
            var populateResult = await PopulateOrder(dto, orderDto);
            if (!populateResult.Succeeded)
            {
                return populateResult;
            }

            orderDto = populateResult.Payload;

            if (existingOrder != null)
            {
                var result = await this.UpdateAsync(orderDto);
                if (!result.Succeeded)
                {
                    return result;
                }
            }
            else
            {
                var result = await this.AddAsync(orderDto);
                if (!result.Succeeded)
                {
                    return result;
                }

                orderDto = result.Payload;

                _backgroundJobClient.Enqueue<SendOrderNotificationJob>(job => job.Execute(orderDto));
            }

            this.Logger.LogInformation("Successfully upserted order {OrderId}.", orderDto.Id);

            return OperationResult<OrderDto>.Success(orderDto);
        }
        catch (Exception ex)
        {
            this.Logger.LogError(ex, "Something went wrong when upserting the Order: {Message}", ex.Message);
            return OperationResult<OrderDto>.Failure("Something went wrong when upserting the Order");
        }

    }

    public async Task<OperationResult> ReviewOrder(string id, OrderReviewDto orderReview)
    {
        try
        {
            var order = await Repo.GetByIdAsync(id);
            if (order is null)
            {
                return OperationResult.Failure(OrderNotFoundMessage);
            }

            var user = _httpContextAccessor.HttpContext?.User;
            var canReviewOrder = CheckOrderReviewEligibility(order, user, id);
            if (!canReviewOrder.Succeeded)
            {
                return canReviewOrder;
            }

            var preparation = await PrepareOrderReviewAsync(order, orderReview, user);
            if (!preparation.Succeeded)
            {
                return preparation;
            }

            var orderDto = Mapper.Map<OrderDto>(order);

            if (orderReview.Status == OrderStatus.Pending)
            {
                return OperationResult.Failure("Order review status cannot be set to Pending.");
            }

            Mapper.Map(orderReview, orderDto);

            if (preparation is OperationResult<(string Comments, DeskOrderDetailsDto Details)> structuredReview)
            {
                var preparedReview = structuredReview.Payload;
                orderDto.DeskOrderDetails = preparedReview.Details;
                orderDto.Comments = preparedReview.Comments;
                orderDto.DocumentData = null;
                orderDto.SupportingDocumentData = null;
            }

            // Ensure SubmitStatus is Pending so it can be processed for submission.
            orderDto.SubmitStatus = SubmitStatus.Pending;

            if (orderDto.OrderRequest?.Referral?.IsDeskOrder == true)
            {
                var deskOrderResult = ApplyDeskOrderReview(orderDto, orderReview);
                if (!deskOrderResult.Succeeded)
                {
                    return deskOrderResult;
                }
            }

            var result = await UpdateAsync(orderDto);

            if (!result.Succeeded)
            {
                return result;
            }

            _backgroundJobClient.Enqueue<SubmitOrderJob>(job => job.Execute(id));
            await _orderSubmittedAck.SendAsync(orderDto, user.UserId());

            return OperationResult.Success();
        }
        catch (Exception ex)
        {
            if (orderReview?.DeskOrderDetails != null)
            {
                this.Logger.LogError("Unexpected error reviewing structured order {OrderId}: {ExceptionType}.",
                    id.SanitizeForLog(), ex.GetType().Name);
            }
            else
            {
                this.Logger.LogError(ex, "Unexpected error reviewing order {OrderId}.", id.SanitizeForLog());
            }

            return OperationResult.Failure("Failed to submit order to CSO.");
        }
    }

    private async Task<OperationResult> PrepareOrderReviewAsync(Order order, OrderReviewDto orderReview, ClaimsPrincipal user)
    {
        if (orderReview.DeskOrderDetails is { } details)
        {
            var authorization = await _authorizationService.AuthorizeAsync(
                user, null, new PermissionRequirement(permissions: Permission.USE_FAMILY_DESK_ORDER_EDITOR));
            if (!authorization.Succeeded)
            {
                return new StructuredOrderReviewForbidden();
            }

            if (order.OrderRequest?.Referral?.CourtListTypeCd != CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE)
            {
                return new InvalidStructuredOrderReview("Structured details are only supported for Provincial Court Family Desk Orders.");
            }

            var prepared = PrepareStructuredReview(orderReview.Comments ?? order.Comments, details);
            if (!prepared.Succeeded)
            {
                return new InvalidStructuredOrderReview([.. prepared.Errors]);
            }

            return prepared;
        }

        var documentScan = await ScanReviewDocumentAsync(orderReview.DocumentData, "signed");
        if (!documentScan.Succeeded)
        {
            return documentScan;
        }

        return await ScanReviewDocumentAsync(orderReview.SupportingDocumentData, "supporting");
    }

    private OperationResult<(string Comments, DeskOrderDetailsDto Details)> PrepareStructuredReview(
        string comments, DeskOrderReviewDetailsDto details)
    {
        var errors = new List<string>();
        string PrepareText(string text, string field, bool required = false)
        {
            string prepared;
            try
            {
                prepared = _csoTextSanitizer.Sanitize(text ?? string.Empty);
            }
            catch (ArgumentException)
            {
                errors.Add($"{field} contains text that cannot be submitted to CSO.");
                return string.Empty;
            }

            if ((required && string.IsNullOrWhiteSpace(prepared))
                || prepared.Any(c => c != '\n' && c is not (>= ' ' and <= '~')))
            {
                errors.Add($"{field} contains text that cannot be submitted to CSO.");
            }

            return prepared;
        }

        var sanitizedComments = PrepareText(comments, "Comments for Registry");
        var sanitizedDetails = new DeskOrderDetailsDto
        {
            ReasonsForRejection = PrepareText(details.Reasons, "Reasons"),
            Directions = PrepareText(details.Directions, "Directions"),
            IsClerkToSign = details.IsClerkToSign,
            OrderTerms = [.. details.OrderTerms.Select((term, index) => new OrderTermDto
            {
                SequenceNumber = index + 1,
                DisplaySortNumber = index + 1,
                Text = PrepareText(term, $"Order term {index + 1}", required: true)
            })]
        };

        return errors.Count == 0
            ? OperationResult<(string, DeskOrderDetailsDto)>.Success((sanitizedComments, sanitizedDetails))
            : OperationResult<(string, DeskOrderDetailsDto)>.Failure([.. errors]);
    }

    private OperationResult CheckOrderReviewEligibility(Order order, ClaimsPrincipal user, string id)
    {
        if (user == null)
        {
            return OperationResult.Failure("No authenticated user context available to review this Order.");
        }

        if (order.JudgeId != user.JudgeId())
        {
            return OperationResult.Failure("Judge is not assigned to review this Order.");
        }

        // Only a Pending order can be reviewed; any other status means it has already been processed.
        if (order.Status != OrderStatus.Pending)
        {
            this.Logger.LogWarning(
                "Order {OrderId} cannot be submitted. Status: {Status}, SubmitStatus: {SubmitStatus}.",
                id.SanitizeForLog(), order.Status, order.SubmitStatus);
            return OperationResult.Failure(OrderAlreadyProcessedMessage);
        }

        return OperationResult.Success();
    }

    private OperationResult ApplyDeskOrderReview(OrderDto orderDto, OrderReviewDto orderReview)
    {
        var deskOrderValidation = ValidateDeskOrder(orderDto);
        if (!deskOrderValidation.Succeeded)
        {
            return deskOrderValidation;
        }

        // Remove appended additional small claims page if it has not been touched by the user.
        if (orderDto.OrderRequest?.Referral?.CourtListTypeCd == CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_SMALL_CLAIMS_TYPE
            && orderReview.IsAppendedPageDirty == false)
        {
            orderDto.DocumentData = RemoveSmallClaimsAdditionalPage(orderDto.DocumentData);
        }

        return OperationResult.Success();
    }

    public override Task<OperationResult<OrderDto>> ValidateAsync(OrderDto dto, bool isEdit = false)
    {
        throw new NotImplementedException();
    }

    public async Task<IEnumerable<OrderViewDto>> GetJudgeOrdersAsync(int judgeId)
    {
        var judgeOrders = await this.Repo.FindAsync(o => o.JudgeId == judgeId);
        return this.Mapper.Map<List<OrderViewDto>>(judgeOrders);
    }

    public async Task<OperationResult> SubmitOrder(string id)
    {
        var order = await Repo.GetByIdAsync(id);
        if (order is null)
        {
            this.Logger.LogWarning("Order {OrderId} not found for submission.", id);
            return OperationResult.Failure(OrderNotFoundMessage);
        }

        // Duplicate or retried jobs must not resubmit (or flip to Error) an order that CSO already accepted.
        if (order.SubmitStatus == SubmitStatus.Submitted)
        {
            this.Logger.LogWarning("Order {OrderId} was already submitted to CSO. Skipping.", id.SanitizeForLog());
            return OperationResult.Success();
        }

        var orderDto = Mapper.Map<OrderDto>(order);
        var isStructured = orderDto.DeskOrderDetails != null;
        orderDto.SubmitAttempts = order.SubmitAttempts.HasValue
            ? order.SubmitAttempts.Value + 1
            : 1;
        var correlationId = Guid.NewGuid();

        try
        {
            var actionDto = await MapToOrderAction(orderDto);
            if (actionDto == null)
            {
                orderDto.SubmitStatus = SubmitStatus.Error;
                var mappingStatusResult = await UpdateAsync(orderDto);
                if (!mappingStatusResult.Succeeded)
                {
                    return mappingStatusResult;
                }
                return OperationResult.Failure("Failed to map Order to OrderAction.");
            }

            double documentId = orderDto.OrderRequest?.Referral?.ReferredDocumentId.GetValueOrDefault() ?? 0;

            await _judicialClient.SaveJudicialActionAsync(
                correlationId,
                documentId,
                actionDto);

            // Cleanup the successful, submitted order to remove potentially private document data and comments.
            orderDto.DocumentData = null;
            orderDto.SupportingDocumentData = null;
            orderDto.Comments = null;
            orderDto.DeskOrderDetails = null;
            orderDto.SubmitStatus = SubmitStatus.Submitted;

            var cleanupResult = await UpdateAsync(orderDto);
            if (!cleanupResult.Succeeded)
            {
                this.Logger.LogWarning("Failed to clean up order post submission {OrderId}.", id);
                return cleanupResult;
            }

            this.Logger.LogInformation("Order {OrderId} submitted to CSO successfully.", id);
            return OperationResult.Success();
        }
        catch (Exception ex)
        {
            if (isStructured)
            {
                // The CSO exception can contain its response body, which may echo judicial text.
                this.Logger.LogError("Unexpected error submitting structured order {OrderId}: {ExceptionType}, CSO status {StatusCode}.",
                    id.SanitizeForLog(), ex.GetType().Name, (ex as CsoApiException)?.StatusCode);
            }
            else
            {
                this.Logger.LogError(ex, "Unexpected error submitting order {OrderId}.", id);
            }

            orderDto.SubmitStatus = SubmitStatus.Error;
            var errorResult = await UpdateAsync(orderDto);
            if (!errorResult.Succeeded)
            {
                return errorResult;
            }

            return ex is DeskOrderExtractionException extractionException
                ? new DeskOrderExtractionFailure(extractionException.Error)
                : OperationResult.Failure("Failed to submit order to CSO.");
        }
    }

    public async Task<OperationResult> RetrySubmitOrderAsync(int packageId, int judgeId)
    {
        var orders = await Repo.FindAsync(o => o.JudgeId == judgeId && o.OrderRequest.Referral.PackageId == packageId);
        var order = orders.FirstOrDefault();
        if (order is null)
        {
            return OperationResult.Failure(OrderNotFoundMessage);
        }

        if (order.SubmitStatus != SubmitStatus.Error)
        {
            return OperationResult.Failure($"Only orders with submit status '{SubmitStatus.Error}' can be retried.");
        }

        _backgroundJobClient.Enqueue<SubmitOrderJob>(job => job.Execute(order.Id));
        this.Logger.LogInformation("Order {OrderId} submission retry enqueued.", order.Id.SanitizeForLog());

        return OperationResult.Success();
    }

    public async Task<OrderViewDto> GetOrderByIdAsync(string id, int judgeId)
    {
        var order = await Repo.GetByIdAsync(id);
        if (order == null || order.JudgeId != judgeId)
        {
            return null;
        }
        return Mapper.Map<OrderViewDto>(order);
    }

    public async Task<byte[]> GetSupportingDocumentByPackageIdAsync(int packageId, int judgeId)
    {
        var orders = await Repo.FindAsync(o => o.JudgeId == judgeId && o.OrderRequest.Referral.PackageId == packageId);
        var data = orders.FirstOrDefault()?.SupportingDocumentData;
        return data is { Length: > 0 } ? data : null;
    }

    public async Task<OperationResult> ReplaceSupportingDocumentByPackageIdAsync(int packageId, int judgeId, byte[] data)
    {
        if (data is not { Length: > 0 })
        {
            return OperationResult.Failure("Supporting document is empty.");
        }

        var orders = await Repo.FindAsync(o => o.JudgeId == judgeId && o.OrderRequest.Referral.PackageId == packageId);
        var order = orders.FirstOrDefault();
        if (order is null)
        {
            return OperationResult.Failure(OrderNotFoundMessage);
        }

        order.SupportingDocumentData = data;
        await Repo.UpdateAsync(order);
        this.InvalidateCache(this.CacheName);

        return OperationResult.Success();
    }

    #region Private Methods

    private async Task<OperationResult> ScanReviewDocumentAsync(string base64Data, string documentLabel)
    {
        if (string.IsNullOrWhiteSpace(base64Data))
        {
            return OperationResult.Success();
        }

        if (!TryDecodeBase64(base64Data, out var bytes))
        {
            return OperationResult.Failure($"The uploaded {documentLabel} document contains invalid base64 content.");
        }

        using var stream = new MemoryStream(bytes);
        var (isClean, _) = await _antiVirusService.ScanAsync(stream);
        if (!isClean)
        {
            return OperationResult.Failure($"The uploaded {documentLabel} document failed the antivirus scan.");
        }

        return OperationResult.Success();
    }

    private static bool TryDecodeBase64(string base64, out byte[] bytes)
    {
        try
        {
            bytes = Convert.FromBase64String(base64);
            return true;
        }
        catch (FormatException)
        {
            bytes = null;
            return false;
        }
    }

    private async Task<OperationResult<OrderDto>> PopulateOrder(OrderRequestDto dto, OrderDto orderDto)
    {
        var styleOfCause = string.Empty;
        Enum.TryParse<CourtClassCd>(dto.CourtClassCd, true, out var courtClass);
        if (CourtFileService.IsCriminalCourtClass(courtClass))
        {
            var criminalFile = await _courtFileService.GetCriminalFileAsync(dto.PhysicalFileId.ToString());
            if (criminalFile != null && criminalFile.Participant != null && criminalFile.Participant.Count > 0)
            {
                var participant = criminalFile.Participant.First();
                styleOfCause = !string.IsNullOrWhiteSpace(participant.LastNm)
                    ? $"{participant.LastNm}, {participant.GivenNm}"
                    : participant.OrgNm;
            }
        }
        else if (CourtFileService.IsCivilCourtClass(courtClass))
        {
            var civilFile = await _courtFileService.GetCivilFileAsync(dto.PhysicalFileId.ToString());
            if (civilFile != null && !string.IsNullOrWhiteSpace(civilFile.PhysicalFileId))
            {
                styleOfCause = civilFile.SocTxt;
            }
        }
        else
        {
            return OperationResult<OrderDto>.Failure($"Unsupported CourtClassCd: {dto.CourtClassCd}.");
        }

        var judges = await _judgeService.GetJudges();
        var judge = judges.FirstOrDefault(j => j.ParticipantId.Equals(dto?.Referral?.SentToPartId));
        if (judge == null)
        {
            return OperationResult<OrderDto>.Failure($"Judge with part id: {dto?.Referral?.SentToPartId} is not found.");
        }

        orderDto.StyleOfCause = styleOfCause;
        orderDto.JudgeId = judge.PersonId;

        return OperationResult<OrderDto>.Success(orderDto);
    }

    private async Task<JudicialAction> MapToOrderAction(OrderDto orderDto)
    {
        var referral = orderDto.OrderRequest?.Referral;
        if (referral?.ReferredDocumentId == null)
        {
            this.Logger.LogError("Order {OrderId} is invalid and cannot be submitted.", orderDto.Id);
            return null;
        }

        var judges = await _judgeService.GetJudges();
        var judge = judges.FirstOrDefault(j => j.PersonId == orderDto.JudgeId);
        if (judge == null)
        {
            this.Logger.LogError("Judge with id: {JudgeId} is not found for Order {OrderId}.", orderDto.JudgeId, orderDto.Id);
            return null;
        }

        var isValidAgencyId = double.TryParse(_requestAgencyIdentifierId, out var agencyId);
        if (!isValidAgencyId)
        {
            this.Logger.LogError("Invalid AgencyIdentifierId configuration value: {AgencyIdentifierId}.", _requestAgencyIdentifierId);
            return null;
        }

        if (judge.ParticipantId is null or 0)
        {
            this.Logger.LogError("Invalid ParticipantId for Judge with id: {JudgeId}.", orderDto.JudgeId);
            return null;
        }

        var actionDto = Mapper.Map<JudicialAction>(orderDto);
        actionDto.OrderTerms ??= [];
        actionDto.ReviewedBy = new Reviewer
        {
            AgencyId = agencyId,
            PaasSeqNo = orderDto.OrderRequest?.Referral?.ReferredByPaasSeqNo.GetValueOrDefault() ?? 0,
            PartId = judge.ParticipantId.Value
        };

        SetActionReviewDates(orderDto, actionDto);

        if (orderDto.OrderRequest?.Referral?.IsDeskOrder == true)
        {
            var deskOrderValidation = ValidateDeskOrder(orderDto);
            if (!deskOrderValidation.Succeeded)
            {
                this.Logger.LogError("Desk Order {OrderId} cannot be submitted: {Reason}",
                    orderDto.Id, string.Join(" ", deskOrderValidation.Errors));
                return null;
            }

            actionDto = PopulateDeskOrderDetails(orderDto, actionDto);
        }

        return actionDto;
    }

    private static void SetActionReviewDates(OrderDto orderDto, JudicialAction actionDto)
    {
        actionDto.RejectedDate = orderDto.Status == OrderStatus.Unapproved && orderDto.ProcessedDate.HasValue
            ? orderDto.ProcessedDate.Value
            : null;

        actionDto.SignedDate = orderDto.Signed && orderDto.ProcessedDate.HasValue
            ? orderDto.ProcessedDate.Value
            : null;
    }

    private static OperationResult ValidateDeskOrder(OrderDto orderDto)
    {
        if (orderDto.Status != OrderStatus.OrderMade)
        {
            return OperationResult.Failure("Incorrect status for submitting a desk order.");
        }

        if (orderDto.Signed && string.IsNullOrWhiteSpace(orderDto.DocumentData))
        {
            return OperationResult.Failure("Desk Order is signed but has no document data.");
        }

        if (!orderDto.Signed)
        {
            if (orderDto.OrderRequest?.Referral?.CourtListTypeCd == CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_SMALL_CLAIMS_TYPE)
            {
                return OperationResult.Failure("Small Claims Desk Order cannot be submitted unsigned.");
            }

            if (string.IsNullOrWhiteSpace(orderDto.SupportingDocumentData)
                && !(orderDto.DeskOrderDetails != null
                    && orderDto.OrderRequest?.Referral?.CourtListTypeCd == CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE))
            {
                return OperationResult.Failure("Family Desk Order is not signed but has no supporting document data.");
            }
        }

        return OperationResult.Success();
    }

    private JudicialAction PopulateDeskOrderDetails(OrderDto orderDto, JudicialAction actionDto)
    {
        if (orderDto.Signed)
        {
            // Desk Order (PSM/PFM) is signed. Nothing else to do.
            return actionDto;
        }

        actionDto.Document = [];
        var structuredDetails = orderDto.DeskOrderDetails;
        var deskOrderDetails = structuredDetails ?? ExtractDeskOrderDetails(orderDto);
        string OutboundText(string text) => structuredDetails == null ? _csoTextSanitizer.Sanitize(text) : text;

        actionDto.Comment = JsonConvert.SerializeObject(new
        {
            comments = OutboundText(actionDto.Comment),
            rejection_reasons = OutboundText(deskOrderDetails.ReasonsForRejection),
            directions = OutboundText(deskOrderDetails.Directions),
            pursuant_to_pcf_rule_169 = deskOrderDetails.IsClerkToSign
        });
        actionDto.OrderTerms = [.. deskOrderDetails.OrderTerms.Select(term => new OrderTerm
            {
                SequenceNumber = term.SequenceNumber,
                Text = OutboundText(term.Text),
                DisplaySortNumber = term.DisplaySortNumber
            })];

        return actionDto;
    }

    private DeskOrderDetailsDto ExtractDeskOrderDetails(OrderDto orderDto)
    {
        DeskOrderDetailsDto details;
        try
        {
            var bytes = Convert.FromBase64String(orderDto.SupportingDocumentData);
            using var stream = new MemoryStream(bytes);
            details = _deskOrderDetailsExtractor.Extract(stream);
        }
        catch (Exception ex) when (ex is not DeskOrderExtractionException)
        {
            throw new DeskOrderExtractionException(DeskOrderExtractionError.Unexpected, ex);
        }

        this.Logger.LogInformation("Reasons for Rejection, Directions and Order Terms extracted successfully for Order {OrderId}.", orderDto.Id);
        return details;
    }

    private string RemoveSmallClaimsAdditionalPage(string base64Pdf)
    {
        ArgumentNullException.ThrowIfNullOrWhiteSpace(base64Pdf);

        if (!TryDecodeBase64(base64Pdf, out var bytes))
        {
            throw new FormatException("The provided base64 string is not valid.");
        }

        using var input = new MemoryStream(bytes);
        using var output = _pdfPageEditor.RemoveLastPage(input);

        return Convert.ToBase64String(output.ToArray());
    }

    #endregion Private Methods
}
