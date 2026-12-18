using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using CSOCommon.Clients.JudicialServices;
using CSOCommon.Models;
using Hangfire;
using JCCommon.Clients.FileServices;
using LazyCache;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using Newtonsoft.Json;
using Scv.Api.Documents;
using Scv.Api.Documents.Extractors;
using Scv.Api.Jobs;
using Scv.Api.Models;
using Scv.Api.SignalR.Notifications;
using Scv.Core.Helpers.Extensions;
using Scv.Core.Infrastructure;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models.Order;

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

public interface IOrderService : ICrudService<OrderDto>
{
    Task<OperationResult> ValidateOrderRequestAsync(OrderRequestDto dto);
    Task<OperationResult<OrderDto>> ProcessOrderRequestAsync(OrderRequestDto dto);
    Task<OperationResult> ReviewOrder(string id, OrderReviewDto orderReview);
    Task<OperationResult<OrderReassignmentJudge[]>> GetReassignmentJudgesAsync(CancellationToken cancellationToken);
    Task<OperationResult<OrderReassignmentResponse>> ReassignOrderAsync(string id, OrderReassignmentRequest request,
        string administratorUserId, CancellationToken cancellationToken);
    Task<bool> DeleteAdminOrderAsync(string id, string administratorUserId, CancellationToken cancellationToken);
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
    internal const string ReassignmentOrderNotFound = "Order not found.";
    internal const string ReassignmentListingUnavailable = "The active judge listing is unavailable.";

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
    private readonly IUserService _userService;
    private readonly IEmailTemplateService _emailTemplateService;
    private readonly IConfiguration _configuration;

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
        IUserService userService,
        IEmailTemplateService emailTemplateService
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
        _userService = userService;
        _emailTemplateService = emailTemplateService;
        _configuration = configuration;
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

    public async Task<OperationResult<OrderReassignmentJudge[]>> GetReassignmentJudgesAsync(CancellationToken cancellationToken)
    {
        var listing = await GetActiveReassignmentJudgesAsync(cancellationToken);
        if (!listing.Succeeded)
        {
            return OperationResult<OrderReassignmentJudge[]>.Failure(ReassignmentListingUnavailable);
        }

        var duplicateJudgeIds = listing.Payload.GroupBy(judge => judge.DisplayName)
            .Where(group => group.Count() > 1)
            .SelectMany(group => group.Select(judge => judge.PersonId))
            .ToArray();
        Dictionary<int, string> emails = [];
        if (duplicateJudgeIds.Length > 0)
        {
            try
            {
                emails = await _userService.GetJudgeEmailsAsync(duplicateJudgeIds);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                Logger.LogWarning(exception, "Unable to load judge emails for order reassignment.");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return OperationResult<OrderReassignmentJudge[]>.Success(listing.Payload
            .Select(judge => new OrderReassignmentJudge(judge.PersonId, judge.DisplayName,
                emails.GetValueOrDefault(judge.PersonId))).ToArray());
    }

    public async Task<OperationResult<OrderReassignmentResponse>> ReassignOrderAsync(string id,
        OrderReassignmentRequest request, string administratorUserId, CancellationToken cancellationToken)
    {
        if (!ObjectId.TryParse(id, out var orderId) || request is null || request.JudgeId <= 0)
        {
            return OperationResult<OrderReassignmentResponse>.Failure("A valid order and target judge are required.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var order = await Repo.GetByIdAsync(orderId.ToString());
        if (order is null)
        {
            return OperationResult<OrderReassignmentResponse>.Failure(ReassignmentOrderNotFound);
        }

        if (order.Status != OrderStatus.Pending || order.SubmitStatus != SubmitStatus.Pending)
        {
            return OperationResult<OrderReassignmentResponse>.Failure("Only pending orders with pending submission can be reassigned.");
        }

        if (request.JudgeId == order.JudgeId)
        {
            return OperationResult<OrderReassignmentResponse>.Failure("Select a different judge.");
        }

        var referral = order.OrderRequest?.Referral;
        if (referral is null)
        {
            return OperationResult<OrderReassignmentResponse>.Failure("The order does not have referral information.");
        }

        var listing = await GetActiveReassignmentJudgesAsync(cancellationToken);
        if (!listing.Succeeded)
        {
            return OperationResult<OrderReassignmentResponse>.Failure(ReassignmentListingUnavailable);
        }

        var judge = listing.Payload.SingleOrDefault(item => item.PersonId == request.JudgeId);
        if (judge is null)
        {
            return OperationResult<OrderReassignmentResponse>.Failure("Select a valid active judge.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        order.JudgeId = judge.PersonId;
        referral.SentToPartId = judge.ParticipantId;
        referral.SentToName = judge.Name;

        await Repo.UpdateAsync(order);
        InvalidateCache(CacheName);
        // Persistence is complete even if the request disconnects or notification fails.
        await NotifyReassignedJudgeAsync(order, judge, administratorUserId);
        return OperationResult<OrderReassignmentResponse>.Success(new(judge.PersonId, judge.Name));
    }

    public async Task<bool> DeleteAdminOrderAsync(string id, string administratorUserId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var order = await Repo.GetByIdAsync(ObjectId.Parse(id).ToString());
        if (order is null)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        await Repo.DeleteAsync(order);
        InvalidateCache(CacheName);
        Logger.LogInformation("Order {OrderId} deleted by administrator {AdministratorId}.",
            order.Id.SanitizeForLog(), administratorUserId.SanitizeForLog());
        return true;
    }

    private sealed record ReassignmentJudge(int PersonId, double ParticipantId, string Name, string DisplayName);

    private async Task<OperationResult<ReassignmentJudge[]>> GetActiveReassignmentJudgesAsync(CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var judges = await _judgeService.GetJudges(
            [
                JudgeService.CHIEF_JUDGE,
                JudgeService.ASSOC_CHIEF_JUDGE,
                JudgeService.REGIONAL_ADMIN_JUDGE,
                JudgeService.PUISNE_JUDGE,
                JudgeService.SENIOR_JUDGE
            ]).WaitAsync(cancellationToken);
            var eligibleJudges = judges
                .Where(judge => judge.PersonId > 0 && judge.ParticipantId is > 0
                    && double.IsFinite(judge.ParticipantId.Value))
                .Select(judge =>
                {
                    var name = $"{judge.FirstName} {judge.LastName}".Trim();
                    var displayName = string.IsNullOrWhiteSpace(judge.FullName) ? name : judge.FullName.Trim();
                    return new ReassignmentJudge(judge.PersonId, judge.ParticipantId.Value, name, displayName);
                })
                .Where(judge => judge.Name.Length > 0)
                .DistinctBy(judge => (judge.PersonId, judge.ParticipantId, judge.Name))
                .GroupBy(judge => judge.PersonId)
                .Where(group => group.Count() == 1)
                .Select(group => group.Single())
                .ToArray();
            return OperationResult<ReassignmentJudge[]>.Success(eligibleJudges);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning(exception, "Unable to load active judges for order reassignment.");
            return OperationResult<ReassignmentJudge[]>.Failure(ReassignmentListingUnavailable);
        }
    }

    private async Task NotifyReassignedJudgeAsync(Order order, ReassignmentJudge judge, string administratorUserId)
    {
        try
        {
            var user = await _userService.GetByJudgeIdAsync(judge.PersonId);
            if (string.IsNullOrWhiteSpace(user?.Email))
            {
                Logger.LogWarning("No email recipient for reassigned order {OrderId} and judge {JudgeId}.",
                    order.Id, judge.PersonId);
                return;
            }

            var administratorName = await GetAdministratorNameAsync(administratorUserId);
            var request = order.OrderRequest;
            await _emailTemplateService.SendEmailTemplateAsync(EmailTemplate.ORDER_MANUAL_REASSIGNMENT, user.Email, new
            {
                JudgeName = judge.Name,
                AdministratorName = administratorName,
                LocationName = request.CourtLocationDesc,
                CaseFileNumber = request.CourtFileNo,
                IsPriority = PriorityTypeDescriptor.IsPriority(request.Referral.PriorityType),
                PriorityTypeDesc = PriorityTypeDescriptor.Describe(request.Referral.PriorityType),
                SupportAccount = _configuration.GetNonEmptyValue("SUPPORT_ACCOUNT")
            });
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Unable to notify the assigned judge for order {OrderId}.", order.Id);
        }
    }

    private async Task<string> GetAdministratorNameAsync(string administratorUserId)
    {
        if (string.IsNullOrWhiteSpace(administratorUserId))
        {
            return null;
        }

        try
        {
            var administrator = await _userService.GetByIdAsync(administratorUserId);
            var name = $"{administrator?.FirstName?.Trim()} {administrator?.LastName?.Trim()}".Trim();
            return name.Length > 0 ? name : null;
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Unable to resolve the administrator name for order reassignment.");
            return null;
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

            var documentScan = await ScanReviewDocumentAsync(orderReview.DocumentData, "signed");
            if (!documentScan.Succeeded)
            {
                return documentScan;
            }

            var supportingScan = await ScanReviewDocumentAsync(orderReview.SupportingDocumentData, "supporting");
            if (!supportingScan.Succeeded)
            {
                return supportingScan;
            }

            var orderDto = Mapper.Map<OrderDto>(order);

            if (orderReview.Status == OrderStatus.Pending)
            {
                return OperationResult.Failure("Order review status cannot be set to Pending.");
            }

            orderReview.Adapt(orderDto);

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
            this.Logger.LogError(ex, "Unexpected error reviewing order {OrderId}.", id.SanitizeForLog());
            return OperationResult.Failure("Failed to submit order to CSO.");
        }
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
            this.Logger.LogError(ex, "Unexpected error submitting order {OrderId}.", id);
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

            if (string.IsNullOrWhiteSpace(orderDto.SupportingDocumentData))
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

        // Family Desk order is not signed, extract directions and terms from the supporting document.
        actionDto.Document = [];

        DeskOrderDetailsDto deskOrderDetails;
        try
        {
            var bytes = Convert.FromBase64String(orderDto.SupportingDocumentData);
            using var stream = new MemoryStream(bytes);
            deskOrderDetails = _deskOrderDetailsExtractor.Extract(stream);
        }
        catch (Exception ex) when (ex is not DeskOrderExtractionException)
        {
            throw new DeskOrderExtractionException(DeskOrderExtractionError.Unexpected, ex);
        }

        this.Logger.LogInformation("Reasons for Rejection, Directions and Order Terms extracted successfully for Order {OrderId}.", orderDto.Id);

        actionDto.Comment = JsonConvert.SerializeObject(new
        {
            comments = _csoTextSanitizer.Sanitize(actionDto.Comment),
            rejection_reasons = _csoTextSanitizer.Sanitize(deskOrderDetails.ReasonsForRejection),
            directions = _csoTextSanitizer.Sanitize(deskOrderDetails.Directions),
            pursuant_to_pcf_rule_169 = deskOrderDetails.IsClerkToSign
        });
        actionDto.OrderTerms = [.. deskOrderDetails.OrderTerms.Select(term => new OrderTerm
            {
                SequenceNumber = term.SequenceNumber,
                Text = _csoTextSanitizer.Sanitize(term.Text),
                DisplaySortNumber = term.DisplaySortNumber
            })];

        return actionDto;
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
