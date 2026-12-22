using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Threading.Tasks;
using Bogus;
using CSOCommon.Clients.JudicialServices;
using CSOCommon.Models;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using JCCommon.Clients.FileServices;
using LazyCache;
using LazyCache.Providers;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Newtonsoft.Json.Linq;
using PCSSCommon.Models;
using Scv.Api.Controllers;
using Scv.Api.Documents;
using Scv.Api.Documents.Extractors;
using Scv.Api.Infrastructure.Mappings;
using Scv.Api.Jobs;
using Scv.Api.Services;
using Scv.Api.SignalR.Notifications;
using Scv.Api.Validators.Order;
using Scv.Core.Helpers;
using Scv.Core.Infrastructure.Authorization;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models;
using Scv.Models.Order;
using Xunit;
using CsoApiException = CSOCommon.Clients.JudicialServices.ApiException;
using W14 = DocumentFormat.OpenXml.Office2010.Word;

namespace tests.api.Services;

public class OrderServiceTests : ServiceTestBase
{
    private readonly Faker _faker;
    private readonly Mock<IRepositoryBase<Order>> _mockOrderRepo;
    private readonly Mock<FileServicesClient> _mockFileServicesClient;
    private readonly CourtFileService _courtFileService;
    private readonly Mock<IJudgeService> _mockJudgeService;
    private readonly Mock<IConfiguration> _mockConfiguration;
    private readonly Mock<ILogger<OrderService>> _mockLogger;
    private readonly Mock<Hangfire.IBackgroundJobClient> _mockBackgroundJobClient;
    private readonly Mock<IHttpContextAccessor> _mockHttpContextAccessor;
    private readonly Mock<IJudicialServicesClient> _mockJudicialClient;
    private readonly Mock<IDeskOrderDetailsExtractor> _mockDeskOrderDetailsExtractor;
    private readonly Mock<ICsoTextSanitizer> _mockCsoTextSanitizer;
    private readonly Mock<IAntiVirusService> _mockAntiVirusService;
    private readonly Mock<IPdfPageEditor> _mockPdfPageEditor;
    private readonly Mock<IAuthorizationService> _mockAuthorizationService;
    private readonly Mock<INotificationService> _mockNotificationService;
    private readonly Mock<ILogger<OrderSubmittedAckNotification>> _mockOrderSubmittedAckLogger;
    private readonly OrderSubmittedAckNotification _orderSubmittedAckNotification;

    private readonly IMapper _mapper;
    private readonly IAppCache _cache;
    private readonly OrderService _orderService;
    private readonly string _requestAgencyIdentifierId;
    private readonly string _requestPartId;
    private readonly string _applicationCode;
    private readonly int _judgeId;

    public OrderServiceTests()
    {
        _faker = new Faker();

        var cachingService = new CachingService(new Lazy<ICacheProvider>(() =>
            new MemoryCacheProvider(new MemoryCache(new MemoryCacheOptions()))));
        _cache = cachingService;

        var config = new TypeAdapterConfig();
        config.Apply(new AccessControlManagementMapping());
        config.Apply(new OrderMapping());
        _mapper = new Mapper(config);

        _mockLogger = new Mock<ILogger<OrderService>>();
        _mockOrderRepo = new Mock<IRepositoryBase<Order>>();
        _mockFileServicesClient = new Mock<FileServicesClient>(MockBehavior.Strict, this.HttpClient);
        _mockJudgeService = new Mock<IJudgeService>();
        _mockConfiguration = new Mock<IConfiguration>();
        _mockBackgroundJobClient = new Mock<Hangfire.IBackgroundJobClient>();
        _mockHttpContextAccessor = new Mock<IHttpContextAccessor>();
        _mockJudicialClient = new Mock<IJudicialServicesClient>();
        _mockDeskOrderDetailsExtractor = new Mock<IDeskOrderDetailsExtractor>();
        _mockCsoTextSanitizer = new Mock<ICsoTextSanitizer>();
        _mockCsoTextSanitizer
            .Setup(s => s.Sanitize(It.IsAny<string>()))
            .Returns((string text) => text);
        _mockAntiVirusService = new Mock<IAntiVirusService>();
        _mockPdfPageEditor = new Mock<IPdfPageEditor>();
        _mockAuthorizationService = new Mock<IAuthorizationService>();
        _mockAuthorizationService
            .Setup(s => s.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<IEnumerable<IAuthorizationRequirement>>()))
            .Returns(async (ClaimsPrincipal user, object resource, IEnumerable<IAuthorizationRequirement> requirements) =>
            {
                var context = new AuthorizationHandlerContext(requirements, user, resource);
                var handler = new PermissionHandler(Mock.Of<ILogger<PermissionHandler>>(), _mockHttpContextAccessor.Object);
                await handler.HandleAsync(context);
                return context.HasSucceeded ? AuthorizationResult.Success() : AuthorizationResult.Failed();
            });
        _mockAntiVirusService
            .Setup(s => s.ScanAsync(It.IsAny<Stream>()))
            .ReturnsAsync((true, "File is clean."));
        _mockOrderSubmittedAckLogger = new Mock<ILogger<OrderSubmittedAckNotification>>();

        _mockNotificationService = new Mock<INotificationService>();

        _orderSubmittedAckNotification = new OrderSubmittedAckNotification(
            _mockNotificationService.Object,
            _mockOrderSubmittedAckLogger.Object);

        _requestAgencyIdentifierId = _faker.Random.Double().ToString();
        _requestPartId = _faker.Random.AlphaNumeric(10);
        _applicationCode = "SCV";

        SetupConfiguration();

        _courtFileService = new CourtFileService(_cache, _mockFileServicesClient.Object, _mockConfiguration.Object);

        _judgeId = _faker.Random.Int(1, 1000);

        _orderService = new OrderService(
            _cache,
            _mapper,
            _mockLogger.Object,
            _mockOrderRepo.Object,
            _courtFileService,
            _mockConfiguration.Object,
            _mockJudgeService.Object,
            _mockBackgroundJobClient.Object,
            _mockHttpContextAccessor.Object,
            _mockJudicialClient.Object,
            _mockDeskOrderDetailsExtractor.Object,
            _mockCsoTextSanitizer.Object,
            _mockAntiVirusService.Object,
            _orderSubmittedAckNotification,
            _mockPdfPageEditor.Object,
            _mockAuthorizationService.Object);
    }

    private static bool HasExpectedCommentJson(string json, string comments, string rejectionReasons, string directions, bool clerkToSign)
    {
        return JToken.DeepEquals(JObject.Parse(json), new JObject
        {
            ["comments"] = comments,
            ["rejection_reasons"] = rejectionReasons,
            ["directions"] = directions,
            ["pursuant_to_pcf_rule_169"] = clerkToSign
        });
    }

    private void SetupConfiguration()
    {
        var mockAppCodeSection = new Mock<IConfigurationSection>();
        mockAppCodeSection.Setup(s => s.Value).Returns(_applicationCode);
        _mockConfiguration.Setup(c => c.GetSection("Request:ApplicationCd")).Returns(mockAppCodeSection.Object);

        var mockAgencySection = new Mock<IConfigurationSection>();
        mockAgencySection.Setup(s => s.Value).Returns(_requestAgencyIdentifierId);
        _mockConfiguration.Setup(c => c.GetSection("Request:AgencyIdentifierId")).Returns(mockAgencySection.Object);

        var mockPartIdSection = new Mock<IConfigurationSection>();
        mockPartIdSection.Setup(s => s.Value).Returns(_requestPartId);
        _mockConfiguration.Setup(c => c.GetSection("Request:PartId")).Returns(mockPartIdSection.Object);
    }

    #region GetJudgeOrders Tests

    [Fact]
    public async Task GetJudgeOrdersAsync_ReturnsAllOrders()
    {
        var orders = new List<Order>
        {
            CreateOrder(),
            CreateOrder()
        };

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync(orders);

        var result = await _orderService.GetJudgeOrdersAsync(_judgeId);

        Assert.NotNull(result);
        Assert.Equal(2, result.Count());
        _mockOrderRepo.Verify(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()), Times.Once);
    }

    [Fact]
    public async Task GetJudgeOrdersAsync_ReturnsEmptyList_WhenNoOrders()
    {
        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([]);

        var result = await _orderService.GetJudgeOrdersAsync(_judgeId);

        Assert.NotNull(result);
        Assert.Empty(result);
        _mockOrderRepo.Verify(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()), Times.Once);
    }

    #endregion

    #region ValidateOrderRequestAsync Tests - Criminal Files

    [Fact]
    public async Task ValidateOrderRequestAsync_ReturnsFailure_WhenInvalidCourtClassCd()
    {
        var orderDto = CreateValidOrderRequestDto();
        orderDto.CourtClassCd = "INVALID";

        var result = await _orderService.ValidateOrderRequestAsync(orderDto);

        Assert.False(result.Succeeded);
        Assert.Contains("Invalid CourtClassCd: INVALID", result.Errors);
    }

    [Fact]
    public async Task ValidateOrderRequestAsync_ReturnsFailure_WhenCriminalFileNotFound()
    {
        var orderRequestDto = CreateValidOrderRequestDto();
        orderRequestDto.CourtClassCd = "A";

        _mockFileServicesClient
            .Setup(c => c.FilesCriminalGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync((CriminalFileDetailResponse)null);

        var result = await _orderService.ValidateOrderRequestAsync(orderRequestDto);

        Assert.False(result.Succeeded);
        Assert.Contains($"Criminal file with id: {orderRequestDto.PhysicalFileId} is not found.", result.Errors);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("Y")]
    [InlineData("T")]
    public async Task ValidateOrderRequestAsync_ValidatesCriminalFile_ForCriminalCourtClasses(string courtClass)
    {
        var orderRequestDto = CreateValidOrderRequestDto();
        orderRequestDto.CourtClassCd = courtClass;
        var judgeId = _faker.Random.Int(1, 1000);

        _mockFileServicesClient
            .Setup(c => c.FilesCriminalGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync(new CriminalFileDetailResponse());

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync([new PersonSearchItem { PersonId = judgeId, ParticipantId = orderRequestDto.Referral.SentToPartId }]);

        var result = await _orderService.ValidateOrderRequestAsync(orderRequestDto);

        Assert.True(result.Succeeded);
        _mockFileServicesClient.Verify(c => c.FilesCriminalGetAsync(
            _requestAgencyIdentifierId,
            _requestPartId,
            _applicationCode,
            orderRequestDto.PhysicalFileId.ToString()), Times.Once);
    }

    #endregion

    #region ValidateOrderRequestAsync Tests - Civil Files

    [Fact]
    public async Task ValidateOrderRequestAsync_ReturnsFailure_WhenCivilFileNotFound()
    {
        var orderRequestDto = CreateValidOrderRequestDto();
        orderRequestDto.CourtClassCd = "C";

        _mockFileServicesClient
            .Setup(c => c.FilesCivilGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync((CivilFileDetailResponse)null);

        var result = await _orderService.ValidateOrderRequestAsync(orderRequestDto);

        Assert.False(result.Succeeded);
        Assert.Contains($"Civil file with id: {orderRequestDto.PhysicalFileId} is not found.", result.Errors);
    }

    [Fact]
    public async Task ValidateOrderRequestAsync_ReturnsFailure_WhenCivilFileHasNoPhysicalFileId()
    {
        var orderRequestDto = CreateValidOrderRequestDto();
        orderRequestDto.CourtClassCd = "F";

        _mockFileServicesClient
            .Setup(c => c.FilesCivilGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync(new CivilFileDetailResponse { PhysicalFileId = string.Empty });

        var result = await _orderService.ValidateOrderRequestAsync(orderRequestDto);

        Assert.False(result.Succeeded);
        Assert.Contains($"Civil file with id: {orderRequestDto.PhysicalFileId} is not found.", result.Errors);
    }

    [Theory]
    [InlineData("C")]
    [InlineData("F")]
    [InlineData("L")]
    [InlineData("M")]
    public async Task ValidateOrderRequestAsync_ValidatesCivilFile_ForCivilCourtClasses(string courtClass)
    {
        var orderRequestDto = CreateValidOrderRequestDto();
        orderRequestDto.CourtClassCd = courtClass;
        var judgeId = _faker.Random.Int(1, 1000);

        _mockFileServicesClient
            .Setup(c => c.FilesCivilGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync(
                new CivilFileDetailResponse
                {
                    SocTxt = _faker.Name.FullName(),
                    PhysicalFileId = orderRequestDto.PhysicalFileId.ToString()
                });

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync([new PersonSearchItem { PersonId = judgeId, ParticipantId = orderRequestDto.Referral.SentToPartId }]);

        var result = await _orderService.ValidateOrderRequestAsync(orderRequestDto);

        Assert.True(result.Succeeded);
        _mockFileServicesClient.Verify(c => c.FilesCivilGetAsync(
            _requestAgencyIdentifierId,
            _requestPartId,
            _applicationCode,
            orderRequestDto.PhysicalFileId.ToString()), Times.Once);
    }

    [Fact]
    public async Task ValidateOrderRequestAsync_ReturnsFailure_WhenUnsupportedCourtClass()
    {
        var orderRequestDto = CreateValidOrderRequestDto();
        orderRequestDto.CourtClassCd = "B";

        var result = await _orderService.ValidateOrderRequestAsync(orderRequestDto);

        Assert.False(result.Succeeded);
        Assert.Contains("Unsupported CourtClassCd: B.", result.Errors);
    }

    #endregion

    #region ValidateOrderRequestAsync Tests - Judge Validation

    [Fact]
    public async Task ValidateOrderRequestAsync_ReturnsFailure_WhenJudgeNotFound()
    {
        var orderRequestDto = CreateValidOrderRequestDto();
        orderRequestDto.CourtClassCd = "A";

        _mockFileServicesClient
            .Setup(c => c.FilesCriminalGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync(new CriminalFileDetailResponse
            {
                Participant =
                [
                    new CriminalParticipant()
                    {
                        LastNm = "Doe",
                        GivenNm = "John",
                    }
                ]
            });

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync([]);

        var result = await _orderService.ValidateOrderRequestAsync(orderRequestDto);

        Assert.False(result.Succeeded);
        Assert.Contains($"Judge with id: {orderRequestDto.Referral.SentToPartId} is not found.", result.Errors);
    }

    [Fact]
    public async Task ValidateOrderRequestAsync_ReturnsSuccess_WhenJudgeExists()
    {
        var orderRequestDto = CreateValidOrderRequestDto();
        orderRequestDto.CourtClassCd = "A";
        var participantId = orderRequestDto.Referral.SentToPartId.GetValueOrDefault();
        var judgeId = _faker.Random.Int(1, 1000);

        _mockFileServicesClient
            .Setup(c => c.FilesCriminalGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync(new CriminalFileDetailResponse
            {
                Participant =
                [
                    new CriminalParticipant()
                    {
                        LastNm = "Doe",
                        GivenNm = "John",
                    }
                ]
            });

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync([new PersonSearchItem { PersonId = judgeId, ParticipantId = participantId }]);

        var result = await _orderService.ValidateOrderRequestAsync(orderRequestDto);

        Assert.True(result.Succeeded);
    }

    #endregion

    #region ProcessOrderRequestAsync Tests

    [Fact]
    public async Task ProcessOrderRequestAsync_CreatesNewOrder_WhenOrderDoesNotExist()
    {
        var orderRequestDto = CreateValidOrderRequestDto();

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([]);

        _mockOrderRepo
            .Setup(r => r.AddAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockFileServicesClient
            .Setup(c => c.FilesCriminalGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync(new CriminalFileDetailResponse
            {
                Participant =
                [
                    new CriminalParticipant()
                    {
                        LastNm = "Doe",
                        GivenNm = "John",
                    }
                ]
            });

        _mockFileServicesClient
            .Setup(c => c.FilesCivilGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync(new CivilFileDetailResponse { SocTxt = "John Doe" });

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync([
                new PersonSearchItem
                {
                    PersonId = 1,
                    ParticipantId = orderRequestDto.Referral.SentToPartId.GetValueOrDefault()
                }]);

        var result = await _orderService.ProcessOrderRequestAsync(orderRequestDto);

        Assert.True(result.Succeeded);
        _mockOrderRepo.Verify(r => r.AddAsync(It.IsAny<Order>()), Times.Once);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task ProcessOrderRequestAsync_UpdatesExistingOrder_WhenOrderExists()
    {
        var orderRequestDto = CreateValidOrderRequestDto();
        var existingOrder = CreateOrder();
        existingOrder.OrderRequest.PhysicalFileId = orderRequestDto.PhysicalFileId;
        existingOrder.OrderRequest.Referral.SentToPartId = orderRequestDto.Referral.SentToPartId;
        existingOrder.OrderRequest.Referral.ReferredDocumentId = orderRequestDto.Referral.ReferredDocumentId;

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([existingOrder]);

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(existingOrder.Id))
            .ReturnsAsync(existingOrder);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockFileServicesClient
                    .Setup(c => c.FilesCriminalGetAsync(
                        _requestAgencyIdentifierId,
                        _requestPartId,
                        _applicationCode,
                        existingOrder.OrderRequest.PhysicalFileId.ToString()))
                    .ReturnsAsync(new CriminalFileDetailResponse
                    {
                        Participant =
                        [
                            new CriminalParticipant()
                    {
                        LastNm = "Doe",
                        GivenNm = "John",
                    }
                        ]
                    });

        _mockFileServicesClient
            .Setup(c => c.FilesCivilGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                existingOrder.OrderRequest.PhysicalFileId.ToString()))
            .ReturnsAsync(new CivilFileDetailResponse { SocTxt = "John Doe" });

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync([
                new PersonSearchItem
                {
                    PersonId = 1,
                    ParticipantId = existingOrder.OrderRequest.Referral.SentToPartId.GetValueOrDefault()
                }]);

        var result = await _orderService.ProcessOrderRequestAsync(orderRequestDto);

        Assert.True(result.Succeeded);
        Assert.Equal(existingOrder.Id, result.Payload.Id);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Once);
        _mockOrderRepo.Verify(r => r.AddAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task ProcessOrderRequestAsync_SetsIdFromExistingOrder_BeforeUpdate()
    {
        var orderDto = CreateValidOrderRequestDto();
        var existingOrderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var existingOrder = CreateOrder();
        existingOrder.Id = existingOrderId;
        existingOrder.OrderRequest.PhysicalFileId = orderDto.PhysicalFileId;
        existingOrder.OrderRequest.Referral.SentToPartId = orderDto.Referral.SentToPartId;
        existingOrder.OrderRequest.Referral.ReferredDocumentId = orderDto.Referral.ReferredDocumentId;

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([existingOrder]);

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(existingOrderId))
            .ReturnsAsync(existingOrder);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockFileServicesClient
            .Setup(c => c.FilesCriminalGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                existingOrder.OrderRequest.PhysicalFileId.ToString()))
            .ReturnsAsync(new CriminalFileDetailResponse
            {
                Participant =
                [
                    new CriminalParticipant()
                    {
                        LastNm = "Doe",
                        GivenNm = "John",
                    }
                ]
            });

        _mockFileServicesClient
            .Setup(c => c.FilesCivilGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                existingOrder.OrderRequest.PhysicalFileId.ToString()))
            .ReturnsAsync(new CivilFileDetailResponse { SocTxt = "John Doe" });

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync([
                new PersonSearchItem
                {
                    PersonId = 1,
                    ParticipantId = existingOrder.OrderRequest.Referral.SentToPartId.GetValueOrDefault()
                }]);

        var result = await _orderService.ProcessOrderRequestAsync(orderDto);

        Assert.True(result.Succeeded);
        Assert.Equal(existingOrderId, result.Payload.Id);
    }

    [Fact]
    public async Task ProcessOrderRequestAsync_ReturnsFailure_WhenExceptionThrown()
    {
        var orderRequestDto = CreateValidOrderRequestDto();

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ThrowsAsync(new Exception("Database error"));

        var result = await _orderService.ProcessOrderRequestAsync(orderRequestDto);

        Assert.False(result.Succeeded);
        Assert.Contains("Something went wrong when upserting the Order", result.Errors);
    }

    [Theory]
    [InlineData(OrderStatus.AwaitingDocumentation)]
    [InlineData(OrderStatus.Approved)]
    [InlineData(OrderStatus.OrderMade)]
    [InlineData(OrderStatus.Unapproved)]
    public async Task ProcessOrderRequestAsync_ReturnsFailure_WhenANonPendingOrderExists(OrderStatus orderStatus)
    {
        var orderRequestDto = CreateValidOrderRequestDto();
        var order = CreateOrder(orderStatus);

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        var result = await _orderService.ProcessOrderRequestAsync(orderRequestDto);

        Assert.False(result.Succeeded);
        Assert.Contains("There's an already existing order that has been processed.", result.Errors);
    }

    [Fact]
    public async Task ProcessOrderRequestAsync_LogsInformation_WhenCreatingNewOrder()
    {
        var orderRequestDto = CreateValidOrderRequestDto();

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([]);

        _mockOrderRepo
            .Setup(r => r.AddAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        await _orderService.ProcessOrderRequestAsync(orderRequestDto);

        _mockLogger.Verify(
            l => l.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString().Contains("Creating new order")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessOrderRequestAsync_LogsInformation_WhenUpdatingExistingOrder()
    {
        var orderDto = CreateValidOrderRequestDto();
        var existingOrder = CreateOrder();
        existingOrder.OrderRequest.PhysicalFileId = orderDto.PhysicalFileId;
        existingOrder.OrderRequest.Referral.SentToPartId = orderDto.Referral.SentToPartId;
        existingOrder.OrderRequest.Referral.ReferredDocumentId = orderDto.Referral.ReferredDocumentId;

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([existingOrder]);

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(existingOrder.Id))
            .ReturnsAsync(existingOrder);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        await _orderService.ProcessOrderRequestAsync(orderDto);

        _mockLogger.Verify(
            l => l.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString().Contains("Updating existing order")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessOrderRequestAsync_LogsError_WhenExceptionOccurs()
    {
        var orderRequestDto = CreateValidOrderRequestDto();

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ThrowsAsync(new Exception("Database error"));

        await _orderService.ProcessOrderRequestAsync(orderRequestDto);

        _mockLogger.Verify(
            l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString().Contains("Something went wrong when upserting the Order")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessOrderRequestAsync_EnqueuesNotificationJob_WhenCreatingNewOrder()
    {
        var orderRequestDto = CreateValidOrderRequestDto();

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([]);

        _mockOrderRepo
            .Setup(r => r.AddAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockFileServicesClient
           .Setup(c => c.FilesCriminalGetAsync(
               _requestAgencyIdentifierId,
               _requestPartId,
               _applicationCode,
               orderRequestDto.PhysicalFileId.ToString()))
           .ReturnsAsync(new CriminalFileDetailResponse
           {
               Participant =
               [
                   new CriminalParticipant()
                    {
                        LastNm = "Doe",
                        GivenNm = "John",
                    }
               ]
           });

        _mockFileServicesClient
            .Setup(c => c.FilesCivilGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync(new CivilFileDetailResponse { SocTxt = "John Doe" });

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync([
                new PersonSearchItem
                {
                    PersonId = 1,
                    ParticipantId = orderRequestDto.Referral.SentToPartId.GetValueOrDefault()
                }]);

        var result = await _orderService.ProcessOrderRequestAsync(orderRequestDto);

        Assert.True(result.Succeeded);
        _mockBackgroundJobClient.Verify(c => c.Create(
            It.IsAny<Hangfire.Common.Job>(),
            It.IsAny<Hangfire.States.IState>()), Times.Once);
    }

    [Fact]
    public async Task ProcessOrderRequestAsync_DoesNotEnqueueNotificationJob_WhenCreationFails()
    {
        var orderRequestDto = CreateValidOrderRequestDto();

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([]);

        _mockOrderRepo
            .Setup(r => r.AddAsync(It.IsAny<Order>()))
            .ThrowsAsync(new Exception("Database error"));

        var result = await _orderService.ProcessOrderRequestAsync(orderRequestDto);

        Assert.False(result.Succeeded);
        _mockBackgroundJobClient.Verify(c => c.Create(
            It.IsAny<Hangfire.Common.Job>(),
            It.IsAny<Hangfire.States.IState>()), Times.Never);
    }

    [Fact]
    public async Task ProcessOrderRequestAsync_DoesNotEnqueueNotificationJob_WhenUpdatingExistingOrder()
    {
        var orderRequestDto = CreateValidOrderRequestDto();
        var existingOrder = CreateOrder();
        existingOrder.OrderRequest.PhysicalFileId = orderRequestDto.PhysicalFileId;
        existingOrder.OrderRequest.Referral.SentToPartId = orderRequestDto.Referral.SentToPartId;
        existingOrder.OrderRequest.Referral.ReferredDocumentId = orderRequestDto.Referral.ReferredDocumentId;

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([existingOrder]);

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(existingOrder.Id))
            .ReturnsAsync(existingOrder);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockFileServicesClient
            .Setup(c => c.FilesCriminalGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync(new CriminalFileDetailResponse
            {
                Participant =
                [
                    new CriminalParticipant()
                    {
                        LastNm = "Doe",
                        GivenNm = "John",
                    }
                ]
            });

        _mockFileServicesClient
            .Setup(c => c.FilesCivilGetAsync(
                _requestAgencyIdentifierId,
                _requestPartId,
                _applicationCode,
                orderRequestDto.PhysicalFileId.ToString()))
            .ReturnsAsync(new CivilFileDetailResponse { SocTxt = "John Doe" });

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync([
                new PersonSearchItem
                {
                    PersonId = 1,
                    ParticipantId = orderRequestDto.Referral.SentToPartId.GetValueOrDefault()
                }]);

        var result = await _orderService.ProcessOrderRequestAsync(orderRequestDto);

        Assert.True(result.Succeeded);
        _mockBackgroundJobClient.Verify(c => c.Create(
            It.IsAny<Hangfire.Common.Job>(),
            It.IsAny<Hangfire.States.IState>()), Times.Never);
    }

    #endregion

    #region ReviewOrder Tests

    [Fact]
    public async Task ReviewOrder_ReturnsFailure_WhenOrderNotFound()
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var orderReview = new OrderReviewDto { Status = OrderStatus.Approved };

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(orderId))
            .ReturnsAsync((Order)null);

        var result = await _orderService.ReviewOrder(orderId, orderReview);

        Assert.False(result.Succeeded);
        Assert.Contains("Order not found", result.Errors);
        _mockOrderRepo.Verify(r => r.GetByIdAsync(orderId), Times.Once);
    }

    [Fact]
    public async Task ReviewOrder_ReturnsFailure_WhenSignedDocumentFailsAntivirusScan()
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var judgeId = _faker.Random.Int(1, 1000);
        var order = CreateOrder();
        order.Id = orderId;
        order.JudgeId = judgeId;

        var orderReview = new OrderReviewDto
        {
            Status = OrderStatus.Approved,
            DocumentData = Convert.ToBase64String([0x25, 0x50, 0x44, 0x46])
        };

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(orderId))
            .ReturnsAsync(order);

        _mockAntiVirusService
            .Setup(s => s.ScanAsync(It.IsAny<Stream>()))
            .ReturnsAsync((false, "Virus detected."));

        SetupHttpContextWithJudge(judgeId);

        var result = await _orderService.ReviewOrder(orderId, orderReview);

        Assert.False(result.Succeeded);
        Assert.Contains("The uploaded signed document failed the antivirus scan.", result.Errors);
    }

    [Fact]
    public async Task ReviewOrder_ReturnsFailure_WhenSupportingDocumentFailsAntivirusScan()
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var judgeId = _faker.Random.Int(1, 1000);
        var order = CreateOrder();
        order.Id = orderId;
        order.JudgeId = judgeId;

        var orderReview = new OrderReviewDto
        {
            Status = OrderStatus.AwaitingDocumentation,
            SupportingDocumentData = Convert.ToBase64String([0x25, 0x50, 0x44, 0x46])
        };

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(orderId))
            .ReturnsAsync(order);

        _mockAntiVirusService
            .Setup(s => s.ScanAsync(It.IsAny<Stream>()))
            .ReturnsAsync((false, "Virus detected."));

        SetupHttpContextWithJudge(judgeId);

        var result = await _orderService.ReviewOrder(orderId, orderReview);

        Assert.False(result.Succeeded);
        Assert.Contains("The uploaded supporting document failed the antivirus scan.", result.Errors);
    }

    [Fact]
    public async Task ReviewOrder_ReturnsFailure_WhenJudgeNotAssignedToOrder()
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var assignedJudgeId = _faker.Random.Int(1, 1000);
        var differentJudgeId = assignedJudgeId + 1;
        var orderReview = new OrderReviewDto { Status = OrderStatus.Approved };

        var order = CreateOrder();
        order.Id = orderId;
        order.OrderRequest.Referral.SentToPartId = assignedJudgeId;

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(orderId))
            .ReturnsAsync(order);

        SetupHttpContextWithJudge(differentJudgeId);

        var result = await _orderService.ReviewOrder(orderId, orderReview);

        Assert.False(result.Succeeded);
        Assert.Contains("Judge is not assigned to review this Order.", result.Errors);
    }

    [Fact]
    public async Task ReviewOrder_ReturnsSuccess_WhenJudgeIsAssignedAndReviewIsValid()
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var judgeId = _faker.Random.Int(1, 1000);
        var orderReview = new OrderReviewDto
        {
            Status = OrderStatus.Approved,
            Comments = "Test notes"
        };

        var order = CreateOrder();
        order.Id = orderId;
        order.JudgeId = judgeId;

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(orderId))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        SetupHttpContextWithJudge(judgeId);

        var result = await _orderService.ReviewOrder(orderId, orderReview);

        Assert.True(result.Succeeded);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Once);
        _mockNotificationService
            .Verify(n => n.NotifyUserWithAckAsync(
                    It.IsAny<string>(),
                    It.IsAny<NotificationDto<OrderSubmittedAckNotificationPayload>>()), Times.Once);
    }

    [Theory]
    [InlineData(OrderStatus.Approved)]
    [InlineData(OrderStatus.Unapproved)]
    [InlineData(OrderStatus.AwaitingDocumentation)]
    [InlineData(OrderStatus.OrderMade)]
    public async Task ReviewOrder_EnqueuesSubmitOrderJob_WhenStatusRequiresSubmission(OrderStatus status)
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var judgeId = _faker.Random.Int(1, 1000);
        var orderReview = new OrderReviewDto { Status = status };

        var order = CreateOrder();
        order.Id = orderId;
        order.JudgeId = judgeId;

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(orderId))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        SetupHttpContextWithJudge(judgeId);

        var result = await _orderService.ReviewOrder(orderId, orderReview);

        Assert.True(result.Succeeded);
        _mockBackgroundJobClient.Verify(c => c.Create(
            It.IsAny<Hangfire.Common.Job>(),
            It.IsAny<Hangfire.States.IState>()), Times.Once);
    }

    [Fact]
    public async Task ReviewOrder_DoesNotEnqueueSubmitOrderJob_WhenStatusDoesNotRequireSubmission()
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var judgeId = _faker.Random.Int(1, 1000);
        var orderReview = new OrderReviewDto { Status = OrderStatus.Pending };

        var order = CreateOrder();
        order.Id = orderId;
        order.JudgeId = judgeId;

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(orderId))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        SetupHttpContextWithJudge(judgeId);

        var result = await _orderService.ReviewOrder(orderId, orderReview);

        Assert.False(result.Succeeded);
        _mockBackgroundJobClient.Verify(c => c.Create(
            It.IsAny<Hangfire.Common.Job>(),
            It.IsAny<Hangfire.States.IState>()), Times.Never);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(null, 0)]
    public async Task ReviewOrder_RemovesAppendedPage_OnlyWhenSmallClaimsDeskOrderIsNotDirty(bool? isAppendedPageDirty, int expectedRemovals)
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var judgeId = _faker.Random.Int(1, 1000);
        var originalBytes = new byte[] { 1, 2, 3 };
        var trimmedBytes = new byte[] { 4, 5 };
        var orderReview = new OrderReviewDto
        {
            Status = OrderStatus.OrderMade,
            Signed = true,
            DocumentData = Convert.ToBase64String(originalBytes),
            IsAppendedPageDirty = isAppendedPageDirty
        };

        var order = CreateOrder();
        order.Id = orderId;
        order.JudgeId = judgeId;
        order.OrderRequest.Referral.CourtListTypeCd = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_SMALL_CLAIMS_TYPE;

        _mockOrderRepo.Setup(r => r.GetByIdAsync(orderId)).ReturnsAsync(order);
        _mockOrderRepo.Setup(r => r.UpdateAsync(It.IsAny<Order>())).Returns(Task.CompletedTask);
        _mockPdfPageEditor
            .Setup(e => e.RemoveLastPage(It.IsAny<MemoryStream>()))
            .Returns(new MemoryStream(trimmedBytes));
        SetupHttpContextWithJudge(judgeId);

        var result = await _orderService.ReviewOrder(orderId, orderReview);

        Assert.True(result.Succeeded);
        _mockPdfPageEditor.Verify(e => e.RemoveLastPage(It.IsAny<MemoryStream>()), Times.Exactly(expectedRemovals));
        var expectedBytes = isAppendedPageDirty == false ? trimmedBytes : originalBytes;
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.Is<Order>(o => o.DocumentData.SequenceEqual(expectedBytes))), Times.Once);
    }

    [Fact]
    public async Task ReviewOrder_ReturnsFailure_WhenRemovingAppendedPageFails()
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var judgeId = _faker.Random.Int(1, 1000);
        var orderReview = new OrderReviewDto
        {
            Status = OrderStatus.OrderMade,
            Signed = true,
            DocumentData = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
            IsAppendedPageDirty = false
        };

        var order = CreateOrder();
        order.Id = orderId;
        order.JudgeId = judgeId;
        order.OrderRequest.Referral.CourtListTypeCd = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_SMALL_CLAIMS_TYPE;

        _mockOrderRepo.Setup(r => r.GetByIdAsync(orderId)).ReturnsAsync(order);
        _mockPdfPageEditor
            .Setup(e => e.RemoveLastPage(It.IsAny<MemoryStream>()))
            .Throws(new InvalidOperationException("boom"));
        SetupHttpContextWithJudge(judgeId);

        var result = await _orderService.ReviewOrder(orderId, orderReview);

        Assert.False(result.Succeeded);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Never);
    }

    [Theory]
    [InlineData(OrderStatus.Approved, SubmitStatus.Submitted)]
    [InlineData(OrderStatus.Approved, SubmitStatus.Error)]
    [InlineData(OrderStatus.OrderMade, SubmitStatus.Pending)]
    [InlineData(OrderStatus.Unapproved, SubmitStatus.Submitted)]
    public async Task ReviewOrder_ReturnsFailure_WhenOrderHasAlreadyBeenProcessed(OrderStatus status, SubmitStatus submitStatus)
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var judgeId = _faker.Random.Int(1, 1000);
        var orderReview = new OrderReviewDto { Status = OrderStatus.Approved };

        var order = CreateOrder(status);
        order.Id = orderId;
        order.JudgeId = judgeId;
        order.SubmitStatus = submitStatus;

        _mockOrderRepo.Setup(r => r.GetByIdAsync(orderId)).ReturnsAsync(order);
        SetupHttpContextWithJudge(judgeId);

        var result = await _orderService.ReviewOrder(orderId, orderReview);

        Assert.False(result.Succeeded);
        Assert.Contains(OrderService.OrderAlreadyProcessedMessage, result.Errors);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Never);
        _mockBackgroundJobClient.Verify(c => c.Create(
            It.IsAny<Hangfire.Common.Job>(),
            It.IsAny<Hangfire.States.IState>()), Times.Never);
    }

    [Fact]
    public async Task ReviewOrder_SetsSubmitStatusToPending_WhenReviewingPendingOrder()
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var judgeId = _faker.Random.Int(1, 1000);
        var orderReview = new OrderReviewDto { Status = OrderStatus.Approved };

        var order = CreateOrder(OrderStatus.Pending);
        order.Id = orderId;
        order.JudgeId = judgeId;
        order.SubmitStatus = SubmitStatus.Error;

        _mockOrderRepo.Setup(r => r.GetByIdAsync(orderId)).ReturnsAsync(order);
        _mockOrderRepo.Setup(r => r.UpdateAsync(It.IsAny<Order>())).Returns(Task.CompletedTask);
        SetupHttpContextWithJudge(judgeId);

        var result = await _orderService.ReviewOrder(orderId, orderReview);

        Assert.True(result.Succeeded);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.Is<Order>(o =>
            o.Status == OrderStatus.Approved && o.SubmitStatus == SubmitStatus.Pending)), Times.Once);
    }

    #endregion

    #region Structured Family Desk Order Tests

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StructuredReview_PersistsAsciiAndSubmitsIdenticalPayloadOnRetry(bool retryWithoutUser)
    {
        var order = SetupPendingDeskOrder();
        order.DocumentData = [1];
        order.SupportingDocumentData = [2];
        UseRealSanitizer();
        var review = new OrderReviewDto
        {
            Status = OrderStatus.OrderMade,
            Comments = "Registry\u00A0“please” notify the applicant.",
            DeskOrderDetails = new()
            {
                Reasons = "The court’s résumé — accepted.",
                Directions = "Notify Dähdzįį.\r\n• Confirm receipt.",
                OrderTerms = ["Plain ASCII term.", "The applicant shall provide:\r\n1. Returns.\n  * Prior year."],
                IsClerkToSign = true
            }
        };

        var result = await ReviewThroughController(order.Id, review);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(OrderStatus.OrderMade, order.Status);
        Assert.Equal(SubmitStatus.Pending, order.SubmitStatus);
        Assert.NotNull(order.ProcessedDate);
        Assert.Empty(order.DocumentData);
        Assert.Empty(order.SupportingDocumentData);
        Assert.Equal("Registry \"please\" notify the applicant.", order.Comments);
        Assert.Equal("The court's resume - accepted.", order.DeskOrderDetails!.ReasonsForRejection);
        Assert.Equal("Notify Dahdzii.\n* Confirm receipt.", order.DeskOrderDetails.Directions);
        Assert.True(order.DeskOrderDetails.IsClerkToSign);
        Assert.Collection(order.DeskOrderDetails.OrderTerms,
            term => Assert.Equal(("Plain ASCII term.", 1, 1), (term.Text, term.SequenceNumber, term.DisplaySortNumber)),
            term => Assert.Equal(("The applicant shall provide:\n1. Returns.\n* Prior year.", 2, 2),
                (term.Text, term.SequenceNumber, term.DisplaySortNumber)));
        VerifySubmitJobs(order.Id, Times.Once());
        _mockOrderRepo.Verify(r => r.UpdateAsync(order), Times.Once);
        _mockNotificationService.Verify(n => n.NotifyUserWithAckAsync(
            It.IsAny<string>(), It.IsAny<NotificationDto<OrderSubmittedAckNotificationPayload>>()), Times.Once);
        _mockJudicialClient.VerifyNoOtherCalls();

        if (retryWithoutUser)
        {
            _mockHttpContextAccessor.Setup(x => x.HttpContext).Returns((HttpContext)null);
        }
        else
        {
            SetupHttpContextWithJudge(order.JudgeId, active: true);
        }

        _mockOrderRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>())).ReturnsAsync([order]);
        var actions = new List<JudicialAction>();
        const string privateResponse = "An echoed private term.";
        _mockJudicialClient
            .Setup(c => c.SaveJudicialActionAsync(
                It.IsAny<Guid>(), order.OrderRequest.Referral.ReferredDocumentId!.Value, It.IsAny<JudicialAction>()))
            .Callback<Guid, double, JudicialAction>((_, _, action) => actions.Add(action))
            .Returns(() => actions.Count == 1
                ? Task.FromException(new CsoApiException("Request failed", 400, privateResponse, null, null))
                : Task.CompletedTask);
        var job = new SubmitOrderJob(_orderService, Mock.Of<ILogger<SubmitOrderJob>>(),
            Mock.Of<IEmailTemplateService>(MockBehavior.Strict), _mockConfiguration.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() => job.Execute(order.Id));

        Assert.Equal(SubmitStatus.Error, order.SubmitStatus);
        Assert.Equal(1, order.SubmitAttempts);
        Assert.True(order.DeskOrderDetails!.IsClerkToSign);
        Assert.Equal(2, order.DeskOrderDetails.OrderTerms.Count);
        Assert.Equal("Registry \"please\" notify the applicant.", order.Comments);
        Assert.DoesNotContain(_mockLogger.Invocations, call =>
            call.Arguments.Any(arg => arg?.ToString()?.Contains(privateResponse, StringComparison.Ordinal) == true));

        Assert.True((await _orderService.RetrySubmitOrderAsync(order.OrderRequest.Referral.PackageId!.Value, order.JudgeId)).Succeeded);
        VerifySubmitJobs(order.Id, Times.Exactly(2));
        await job.Execute(order.Id);
        await job.Execute(order.Id);

        Assert.Equal(2, actions.Count);
        Assert.All(actions, action =>
        {
            Assert.Empty(action.Document);
            Assert.Equal("ORDM", action.DecisionCode);
            Assert.False(action.SignatureApplied);
            Assert.Null(action.SignedDate);
            Assert.Equal(order.ProcessedDate!.Value, action.ActionDate);
            Assert.True(HasExpectedCommentJson(action.Comment, "Registry \"please\" notify the applicant.",
                "The court's resume - accepted.", "Notify Dahdzii.\n* Confirm receipt.", true));
            Assert.Equal(new[] { ("Plain ASCII term.", 1d, 1d), ("The applicant shall provide:\n1. Returns.\n* Prior year.", 2d, 2d) },
                action.OrderTerms.Select(term => (term.Text, term.SequenceNumber, term.DisplaySortNumber)));
        });
        Assert.Equal(SubmitStatus.Submitted, order.SubmitStatus);
        Assert.Equal(2, order.SubmitAttempts);
        Assert.Null(order.DeskOrderDetails);
        Assert.Null(order.Comments);
        _mockAuthorizationService.Verify(s => s.AuthorizeAsync(
            It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<IEnumerable<IAuthorizationRequirement>>()), Times.Once);
        _mockCsoTextSanitizer.Verify(s => s.Sanitize(It.IsAny<string>()), Times.Exactly(5));
        _mockDeskOrderDetailsExtractor.VerifyNoOtherCalls();
        _mockAntiVirusService.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task StructuredReview_AllowsCommentsOnlyAndSubmitsAnEmptyTermArray()
    {
        var order = SetupPendingDeskOrder();
        UseRealSanitizer();

        Assert.IsType<NoContentResult>(await ReviewThroughController(order.Id, new()
        {
            Status = OrderStatus.OrderMade,
            Comments = "Registry only.",
            DeskOrderDetails = new()
        }));
        Assert.True((await _orderService.SubmitOrder(order.Id)).Succeeded);

        _mockJudicialClient.Verify(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(),
            It.Is<JudicialAction>(action => action.OrderTerms.Count == 0
                && HasExpectedCommentJson(action.Comment, "Registry only.", "", "", false))), Times.Once);
    }

    [Theory]
    [InlineData("missing permission", StatusCodes.Status403Forbidden)]
    [InlineData("inactive", StatusCodes.Status403Forbidden)]
    [InlineData("other judge", StatusCodes.Status500InternalServerError)]
    [InlineData("processed", StatusCodes.Status400BadRequest)]
    [InlineData("missing order", StatusCodes.Status404NotFound)]
    [InlineData(CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_SMALL_CLAIMS_TYPE, StatusCodes.Status400BadRequest)]
    [InlineData(CourtListTypeDescriptor.FAMILY_COURT_LIST_TYPE, StatusCodes.Status400BadRequest)]
    [InlineData(CourtListTypeDescriptor.SMALL_CLAIMS_COURT_LIST_TYPE, StatusCodes.Status400BadRequest)]
    [InlineData("unknown type", StatusCodes.Status400BadRequest)]
    public async Task StructuredReview_RejectsIneligibleRequestsWithoutSideEffects(string scenario, int statusCode)
    {
        var order = SetupPendingDeskOrder();
        switch (scenario)
        {
            case "missing permission":
                SetupHttpContextWithJudge(order.JudgeId, active: true);
                break;
            case "inactive":
                SetupHttpContextWithJudge(order.JudgeId, hasEditorPermission: true);
                break;
            case "other judge":
                SetupHttpContextWithJudge(order.JudgeId + 1, active: true, hasEditorPermission: true);
                break;
            case "processed":
                order.Status = OrderStatus.OrderMade;
                break;
            case "missing order":
                _mockOrderRepo.Setup(r => r.GetByIdAsync(order.Id)).ReturnsAsync((Order)null);
                break;
            default:
                order.OrderRequest.Referral.CourtListTypeCd = scenario;
                break;
        }

        var result = await ReviewThroughController(order.Id, new() { Status = OrderStatus.OrderMade, DeskOrderDetails = new() });

        Assert.Equal(statusCode, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
        AssertNoSubmissionSideEffects();
        Assert.Null(order.DeskOrderDetails);
        Assert.Null(order.ProcessedDate);
    }

    [Theory]
    [InlineData("Comments for Registry", "\u0001unsafe")]
    [InlineData("Reasons", "untransliterated\u00E9")]
    [InlineData("Directions", "\u007Funsafe")]
    [InlineData("Order term 2", "")]
    public async Task StructuredReview_RejectsInvalidSanitizerOutputBeforePersistence(string field, string sanitized)
    {
        const string privateInput = "Private wording";
        var order = SetupPendingDeskOrder();
        UseRealSanitizer();
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(privateInput)).Returns(sanitized);
        var review = new OrderReviewDto
        {
            Status = OrderStatus.OrderMade,
            Comments = field == "Comments for Registry" ? privateInput : null,
            DeskOrderDetails = new()
            {
                Reasons = field == "Reasons" ? privateInput : null,
                Directions = field == "Directions" ? privateInput : null,
                OrderTerms = field == "Order term 2" ? ["Valid.", privateInput] : []
            }
        };

        var result = await ReviewThroughController(order.Id, review);

        var error = JObject.FromObject(Assert.IsType<BadRequestObjectResult>(result).Value!)["error"]![0]!.Value<string>();
        Assert.Equal($"{field} contains text that cannot be submitted to CSO.", error);
        AssertNoSubmissionSideEffects();
        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.Null(order.ProcessedDate);
    }

    [Fact]
    public async Task StructuredReview_RejectsConflictingRepresentationsBeforeServiceSideEffects()
    {
        var order = SetupPendingDeskOrder();
        var result = await ReviewThroughController(order.Id, new()
        {
            Status = OrderStatus.OrderMade,
            DocumentData = "signed document",
            SupportingDocumentData = "supporting document",
            DeskOrderDetails = new()
        });

        Assert.Equal(2, Assert.IsAssignableFrom<IEnumerable<string>>(Assert.IsType<BadRequestObjectResult>(result).Value).Count());
        _mockOrderRepo.Verify(r => r.GetByIdAsync(It.IsAny<string>()), Times.Never);
        AssertNoSubmissionSideEffects();
    }

    [Fact]
    public async Task StructuredReview_DoesNotEnqueueOrAcknowledgeWhenPersistenceFails()
    {
        var order = SetupPendingDeskOrder();
        UseRealSanitizer();
        _mockOrderRepo.Setup(r => r.UpdateAsync(order)).ThrowsAsync(new InvalidOperationException("Persistence failed."));

        var result = await ReviewThroughController(order.Id, new() { Status = OrderStatus.OrderMade, DeskOrderDetails = new() });

        Assert.Equal(StatusCodes.Status500InternalServerError, Assert.IsType<ObjectResult>(result).StatusCode);
        _mockOrderRepo.Verify(r => r.UpdateAsync(order), Times.Once);
        _mockBackgroundJobClient.VerifyNoOtherCalls();
        _mockNotificationService.VerifyNoOtherCalls();
        _mockJudicialClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SubmitStructuredDeskOrder_PreservesCleanupFailureBehavior()
    {
        var order = SetupPendingDeskOrder();
        UseRealSanitizer();
        Assert.IsType<NoContentResult>(await ReviewThroughController(order.Id, new() { Status = OrderStatus.OrderMade, DeskOrderDetails = new() }));
        _mockOrderRepo.Setup(r => r.UpdateAsync(order)).ThrowsAsync(new InvalidOperationException("Cleanup failed."));

        var result = await _orderService.SubmitOrder(order.Id);

        Assert.False(result.Succeeded);
        Assert.Contains("Error when updating data.", result.Errors);
        _mockOrderRepo.Verify(r => r.UpdateAsync(order), Times.Exactly(2));
        _mockJudicialClient.Verify(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()), Times.Once);
    }

    [Theory]
    [InlineData(CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE, false)]
    [InlineData(CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE, true)]
    [InlineData(CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_SMALL_CLAIMS_TYPE, true)]
    public async Task ReviewDeskOrder_PreservesDocumentWorkflowsWithoutEditorPermission(string courtListType, bool signed)
    {
        var order = SetupPendingDeskOrder(courtListType);
        SetupHttpContextWithJudge(order.JudgeId, active: true);
        UseRealSanitizer();
        _mockDeskOrderDetailsExtractor.Setup(e => e.Extract(It.IsAny<Stream>())).Returns(new DeskOrderDetailsDto());
        byte[] pdf = [0x25, 0x50, 0x44, 0x46];
        byte[] word = [0x50, 0x4B, 0x03, 0x04];
        var review = new OrderReviewDto
        {
            Status = OrderStatus.OrderMade,
            Signed = signed,
            DocumentData = signed ? Convert.ToBase64String(pdf) : null,
            SupportingDocumentData = signed ? null : Convert.ToBase64String(word)
        };

        Assert.IsType<NoContentResult>(await ReviewThroughController(order.Id, review));
        Assert.True((await _orderService.SubmitOrder(order.Id)).Succeeded);

        _mockAuthorizationService.VerifyNoOtherCalls();
        _mockDeskOrderDetailsExtractor.Verify(e => e.Extract(It.IsAny<Stream>()), signed ? Times.Never() : Times.Once());
        _mockJudicialClient.Verify(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(),
            It.Is<JudicialAction>(action => action.SignatureApplied == signed
                && (signed ? action.Document.SequenceEqual(pdf) : action.Document.Length == 0))), Times.Once);
    }

    #endregion

    #region SubmitOrder Tests

    [Fact]
    public async Task SubmitOrder_ReturnsSuccessWithoutResubmitting_WhenOrderAlreadySubmitted()
    {
        var order = CreateOrder(OrderStatus.Approved);
        order.SubmitStatus = SubmitStatus.Submitted;

        _mockOrderRepo.Setup(r => r.GetByIdAsync(order.Id)).ReturnsAsync(order);

        var result = await _orderService.SubmitOrder(order.Id);

        Assert.True(result.Succeeded);
        _mockJudicialClient.Verify(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()), Times.Never);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task SubmitOrder_ReturnsFailure_WhenOrderNotFound()
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(orderId))
            .ReturnsAsync((Order)null);

        var result = await _orderService.SubmitOrder(orderId);

        Assert.False(result.Succeeded);
        Assert.Contains("Order not found", result.Errors);
    }

    [Fact]
    public async Task SubmitOrder_ReturnsFailure_WhenMappingFails()
    {
        var order = CreateOrder();
        order.SubmitAttempts = 2;
        order.OrderRequest.Referral.ReferredDocumentId = null;

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        var result = await _orderService.SubmitOrder(order.Id);

        Assert.False(result.Succeeded);
        Assert.Contains("Failed to map Order to OrderAction.", result.Errors);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.Is<Order>(o => o.SubmitAttempts == 3)), Times.Once);
        _mockJudicialClient.Verify(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()), Times.Never);
    }

    [Fact]
    public async Task SubmitOrder_ReturnsSuccess_WhenCsoSubmitSucceeds()
    {
        var order = CreateOrder();
        order.SubmitAttempts = 2;
        SetupHttpContextWithGuid();

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockJudicialClient
            .Setup(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()))
            .Returns(() => Task.CompletedTask);

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync(
            [
                new PersonSearchItem
                {
                    PersonId = order.JudgeId,
                    ParticipantId = order.OrderRequest.Referral.SentToPartId.GetValueOrDefault()
                }
            ]);

        var result = await _orderService.SubmitOrder(order.Id);

        Assert.True(result.Succeeded);
        _mockJudicialClient.Verify(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()), Times.Once);
        _mockCsoTextSanitizer.Verify(s => s.Sanitize(It.IsAny<string>()), Times.Never);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.Is<Order>(o => o.SubmitAttempts == 3)), Times.Once);
    }

    [Fact]
    public async Task SubmitDeskOrder_ReturnsSuccess_WhenCsoSubmitSucceeds()
    {
        var fakeComment = _faker.Lorem.Sentence();
        var fakeDirections = "Registry “must” review cafés — today…";
        var fakeOrderTerm = "Pay $50 – then file résumé • exhibit";
        var sanitizedDirections = "Registry \"must\" review cafes - today...";
        var sanitizedOrderTerm = "Pay $50 - then file resume * exhibit";
        var sanitizedComment = "Sanitized comment with \"quotes\" and \\backslash\nNew line";

        var order = CreateOrder();
        order.SubmitAttempts = 2;
        order.OrderRequest.Referral.CourtListTypeCd = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE;
        order.SupportingDocumentData = _faker.Random.Bytes(32);
        order.Status = OrderStatus.OrderMade;
        order.Comments = fakeComment;
        SetupHttpContextWithGuid();

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockJudicialClient
            .Setup(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()))
            .Returns(() => Task.CompletedTask);

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync(
            [
                new PersonSearchItem
                {
                    PersonId = order.JudgeId,
                    ParticipantId = order.OrderRequest.Referral.SentToPartId.GetValueOrDefault()
                }
            ]);

        _mockDeskOrderDetailsExtractor.Setup(d => d.Extract(It.IsAny<Stream>()))
            .Returns(new DeskOrderDetailsDto
            {
                Directions = fakeDirections,
                OrderTerms = [new() { Text = fakeOrderTerm }],
            });
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(fakeDirections)).Returns(sanitizedDirections);
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(fakeOrderTerm)).Returns(sanitizedOrderTerm);
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(fakeComment)).Returns(sanitizedComment);
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(null)).Returns(string.Empty);

        var result = await _orderService.SubmitOrder(order.Id);

        Assert.True(result.Succeeded);
        _mockJudicialClient
            .Verify(c =>
                c.SaveJudicialActionAsync(It.IsAny<Guid>(),
                It.IsAny<double>(),
                It.Is<JudicialAction>(ja =>
                    HasExpectedCommentJson(ja.Comment, sanitizedComment, string.Empty, sanitizedDirections, false)
                    && ja.OrderTerms.Count == 1
                    && ja.OrderTerms.First().Text == sanitizedOrderTerm
                    && ja.Document.Length == 0
                )),
                Times.Once);
        _mockCsoTextSanitizer.Verify(s => s.Sanitize(fakeDirections), Times.Once);
        _mockCsoTextSanitizer.Verify(s => s.Sanitize(fakeOrderTerm), Times.Once);
        _mockCsoTextSanitizer.Verify(s => s.Sanitize(fakeComment), Times.Once);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.Is<Order>(o => o.SubmitAttempts == 3)), Times.Once);
    }

    [Fact]
    public async Task SubmitDeskOrder_SetsClerkDesignationFlag_WhenIsClerkToSignIsTrue()
    {
        var fakeComment = _faker.Lorem.Sentence();
        var fakeDirections = "Registry “must” review cafés — today…";
        var fakeOrderTerm = "Pay $50 – then file résumé • exhibit";
        var sanitizedDirections = "Registry \"must\" review cafes - today...";
        var sanitizedOrderTerm = "Pay $50 - then file resume * exhibit";

        var order = CreateOrder();
        order.SubmitAttempts = 2;
        order.OrderRequest.Referral.CourtListTypeCd = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE;
        order.SupportingDocumentData = _faker.Random.Bytes(32);
        order.Status = OrderStatus.OrderMade;
        order.Comments = fakeComment;
        SetupHttpContextWithGuid();

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockJudicialClient
            .Setup(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()))
            .Returns(() => Task.CompletedTask);

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync(
            [
                new PersonSearchItem
                {
                    PersonId = order.JudgeId,
                    ParticipantId = order.OrderRequest.Referral.SentToPartId.GetValueOrDefault()
                }
            ]);

        _mockDeskOrderDetailsExtractor.Setup(d => d.Extract(It.IsAny<Stream>()))
            .Returns(new DeskOrderDetailsDto
            {
                Directions = fakeDirections,
                OrderTerms = [new() { Text = fakeOrderTerm }],
                IsClerkToSign = true,
            });
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(fakeDirections)).Returns(sanitizedDirections);
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(fakeOrderTerm)).Returns(sanitizedOrderTerm);
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(null)).Returns(string.Empty);

        var result = await _orderService.SubmitOrder(order.Id);

        Assert.True(result.Succeeded);
        _mockJudicialClient
            .Verify(c =>
                c.SaveJudicialActionAsync(It.IsAny<Guid>(),
                It.IsAny<double>(),
                It.Is<JudicialAction>(ja =>
                    HasExpectedCommentJson(ja.Comment, fakeComment, string.Empty, sanitizedDirections, true)
                    && ja.OrderTerms.Count == 1
                    && ja.OrderTerms.First().Text == sanitizedOrderTerm
                    && ja.Document.Length == 0
                )),
                Times.Once);
        _mockCsoTextSanitizer.Verify(s => s.Sanitize(fakeDirections), Times.Once);
        _mockCsoTextSanitizer.Verify(s => s.Sanitize(fakeOrderTerm), Times.Once);
        _mockCsoTextSanitizer.Verify(s => s.Sanitize(fakeComment), Times.Once);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.Is<Order>(o => o.SubmitAttempts == 3)), Times.Once);
    }

    [Fact]
    public async Task SubmitDeskOrder_IncludesEmptyComment_WhenNoCommentsProvidedAndClerkDesignated()
    {
        var fakeDirections = _faker.Lorem.Sentence();
        var fakeOrderTerm = _faker.Lorem.Sentence();
        var sanitizedDirections = _faker.Lorem.Sentence();
        var sanitizedOrderTerm = _faker.Lorem.Sentence();

        var order = CreateOrder();
        order.SubmitAttempts = 2;
        order.OrderRequest.Referral.CourtListTypeCd = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE;
        order.SupportingDocumentData = _faker.Random.Bytes(32);
        order.Status = OrderStatus.OrderMade;
        order.Comments = null;
        SetupHttpContextWithGuid();

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockJudicialClient
            .Setup(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()))
            .Returns(() => Task.CompletedTask);

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync(
            [
                new PersonSearchItem
                {
                    PersonId = order.JudgeId,
                    ParticipantId = order.OrderRequest.Referral.SentToPartId.GetValueOrDefault()
                }
            ]);

        _mockDeskOrderDetailsExtractor.Setup(d => d.Extract(It.IsAny<Stream>()))
            .Returns(new DeskOrderDetailsDto
            {
                Directions = fakeDirections,
                OrderTerms = [new() { Text = fakeOrderTerm }],
                IsClerkToSign = true,
            });
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(fakeDirections)).Returns(sanitizedDirections);
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(fakeOrderTerm)).Returns(sanitizedOrderTerm);
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(null)).Returns(string.Empty);

        var result = await _orderService.SubmitOrder(order.Id);

        Assert.True(result.Succeeded);
        _mockJudicialClient
            .Verify(c =>
                c.SaveJudicialActionAsync(It.IsAny<Guid>(),
                It.IsAny<double>(),
                It.Is<JudicialAction>(ja =>
                    HasExpectedCommentJson(ja.Comment, string.Empty, string.Empty, sanitizedDirections, true)
                    && ja.OrderTerms.Count == 1
                    && ja.OrderTerms.First().Text == sanitizedOrderTerm
                    && ja.Document.Length == 0
                )),
                Times.Once);
        _mockCsoTextSanitizer.Verify(s => s.Sanitize(null), Times.Exactly(2));
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.Is<Order>(o => o.SubmitAttempts == 3)), Times.Once);
    }

    [Fact]
    public async Task SubmitFamilyDeskOrder_SanitizesWordSpecificCharacters_WhenSendingToCso()
    {
        const string comment = "Desk order note";
        const string extractedRejectionReason = "Rejecting bécausé XYZ";
        const string extractedDirections = "Registry “must” review cafés — today…";
        const string extractedOrderTerm = "Pay $50 – then file résumé • exhibit";

        var order = CreateOrder();
        order.SubmitAttempts = 2;
        order.OrderRequest.Referral.CourtListTypeCd = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE;
        using var deskOrderDocument = BuildDocxStream(body =>
        {
            body.AppendChild(ParagraphOf(DeskOrderDetailsExtractor.REJECTION_REASONS_LABEL));
            body.AppendChild(ParagraphOf(extractedRejectionReason));
            body.AppendChild(ParagraphOf(DeskOrderDetailsExtractor.DIRECTIONS_LABEL));
            body.AppendChild(ParagraphOf(extractedDirections));
            body.AppendChild(ParagraphOf(DeskOrderDetailsExtractor.ORDER_TERMS_LABEL));
            body.AppendChild(ParagraphOf(extractedOrderTerm));
            body.AppendChild(SignatureSdt());
        });

        order.SupportingDocumentData = deskOrderDocument.ToArray();
        order.Status = OrderStatus.OrderMade;
        order.Comments = comment;
        SetupHttpContextWithGuid();

        var orderService = new OrderService(
            _cache,
            _mapper,
            _mockLogger.Object,
            _mockOrderRepo.Object,
            _courtFileService,
            _mockConfiguration.Object,
            _mockJudgeService.Object,
            _mockBackgroundJobClient.Object,
            _mockHttpContextAccessor.Object,
            _mockJudicialClient.Object,
            new DeskOrderDetailsExtractor(),
            new CsoTextSanitizer(),
            _mockAntiVirusService.Object,
            _orderSubmittedAckNotification,
            _mockPdfPageEditor.Object,
            _mockAuthorizationService.Object);

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockJudicialClient
            .Setup(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()))
            .Returns(() => Task.CompletedTask);

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync(
            [
                new PersonSearchItem
                {
                    PersonId = order.JudgeId,
                    ParticipantId = order.OrderRequest.Referral.SentToPartId.GetValueOrDefault()
                }
            ]);

        var result = await orderService.SubmitOrder(order.Id);

        Assert.True(result.Succeeded);
        _mockJudicialClient
            .Verify(c =>
                c.SaveJudicialActionAsync(It.IsAny<Guid>(),
                It.IsAny<double>(),
                It.Is<JudicialAction>(ja =>
                    HasExpectedCommentJson(ja.Comment, "Desk order note", "Rejecting because XYZ", "Registry \"must\" review cafes - today...", false)
                    && ja.OrderTerms.Count == 1
                    && ja.OrderTerms.First().Text == "Pay $50 - then file resume * exhibit"
                    && ja.OrderTerms.First().SequenceNumber == 1
                    && ja.OrderTerms.First().DisplaySortNumber == 1
                    && ja.Document.Length == 0
                )),
                Times.Once);
    }

    [Fact]
    public async Task SubmitFamilyDeskOrder_WordAndStructuredReviews_MapToEquivalentCsoFields()
    {
        const string comments = "REGISTRY_COMMENT_MARKER";
        const string reasons = "REASONS_MARKER";
        const string directions = "DIRECTIONS_MARKER";
        const string firstTerm = "FIRST_TERM_MARKER";
        const string secondTerm = "SECOND_TERM_MARKER";
        const int wordDocumentId = 43;
        const int structuredDocumentId = 44;

        using var document = BuildDocxStream(body =>
        {
            body.AppendChild(ParagraphOf(DeskOrderDetailsExtractor.REJECTION_REASONS_LABEL));
            body.AppendChild(ParagraphOf(reasons));
            body.AppendChild(ParagraphOf(DeskOrderDetailsExtractor.DIRECTIONS_LABEL));
            body.AppendChild(ParagraphOf(directions));
            body.AppendChild(ParagraphOf(DeskOrderDetailsExtractor.ORDER_TERMS_LABEL));
            body.AppendChild(ParagraphOf(firstTerm));
            body.AppendChild(ParagraphOf(secondTerm));
            body.AppendChild(SignatureSdt());
            var clerkApproval = ParagraphOf(DeskOrderDetailsExtractor.CLERK_APPROVAL_LABEL);
            clerkApproval.AppendChild(new SdtRun(
                new SdtProperties(new W14.SdtContentCheckBox(new W14.Checked { Val = W14.OnOffValues.True })),
                new SdtContentRun(new Run(new Text("[checkbox]")))));
            body.AppendChild(clerkApproval);
        });

        UseRealSanitizer();
        var extractor = new DeskOrderDetailsExtractor();
        _mockDeskOrderDetailsExtractor.Setup(d => d.Extract(It.IsAny<Stream>()))
            .Returns((Stream stream) => extractor.Extract(stream));
        _mockOrderRepo.Setup(r => r.UpdateAsync(It.IsAny<Order>())).Returns(Task.CompletedTask);
        var actions = new List<(double DocumentId, JudicialAction Action)>();
        _mockJudicialClient
            .Setup(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()))
            .Callback<Guid, double, JudicialAction>((_, documentId, action) => actions.Add((documentId, action)))
            .Returns(Task.CompletedTask);

        var wordOrder = SetupUnsignedFamilyDeskOrder(document.ToArray());
        wordOrder.Comments = comments;
        wordOrder.OrderRequest.Referral.ReferredDocumentId = wordDocumentId;
        Assert.True((await _orderService.SubmitOrder(wordOrder.Id)).Succeeded);

        var structuredOrder = SetupUnsignedFamilyDeskOrder([]);
        structuredOrder.Comments = comments;
        structuredOrder.OrderRequest.Referral.ReferredDocumentId = structuredDocumentId;
        structuredOrder.DeskOrderDetails = new()
        {
            ReasonsForRejection = reasons,
            Directions = directions,
            IsClerkToSign = true,
            OrderTerms =
            [
                new() { Text = firstTerm, SequenceNumber = 1, DisplaySortNumber = 1 },
                new() { Text = secondTerm, SequenceNumber = 2, DisplaySortNumber = 2 }
            ]
        };
        Assert.True((await _orderService.SubmitOrder(structuredOrder.Id)).Succeeded);

        Assert.Equal(new double[] { wordDocumentId, structuredDocumentId }, actions.Select(call => call.DocumentId));
        Assert.All(actions, call =>
        {
            var action = call.Action;
            Assert.True(HasExpectedCommentJson(action.Comment, comments, reasons, directions, true));
            Assert.Collection(action.OrderTerms,
                term => Assert.Equal((firstTerm, 1d, 1d), (term.Text, term.SequenceNumber, term.DisplaySortNumber)),
                term => Assert.Equal((secondTerm, 2d, 2d), (term.Text, term.SequenceNumber, term.DisplaySortNumber)));
            Assert.Equal("ORDM", action.DecisionCode);
            Assert.False(action.SignatureApplied);
            Assert.Empty(action.Document);
        });
    }

    [Fact]
    public async Task SubmitSmallClaimsDeskOrder_ReturnsFailure_WhenUnsigned()
    {
        const string comment = "Desk order note";
        const string extractedDirections = "Registry “must” review cafés — today…";
        const string extractedOrderTerm = "Pay $50 – then file résumé • exhibit";

        var order = CreateOrder();
        order.Signed = false;
        order.SubmitAttempts = 2;
        order.OrderRequest.Referral.CourtListTypeCd = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_SMALL_CLAIMS_TYPE;
        using var deskOrderDocument = BuildDocxStream(body =>
        {
            body.AppendChild(ParagraphOf(DeskOrderDetailsExtractor.DIRECTIONS_LABEL));
            body.AppendChild(ParagraphOf(extractedDirections));
            body.AppendChild(ParagraphOf(DeskOrderDetailsExtractor.ORDER_TERMS_LABEL));
            body.AppendChild(ParagraphOf(extractedOrderTerm));
            body.AppendChild(SignatureSdt());
        });

        order.SupportingDocumentData = deskOrderDocument.ToArray();
        order.Status = OrderStatus.OrderMade;
        order.Comments = comment;
        SetupHttpContextWithGuid();

        var orderService = new OrderService(
            _cache,
            _mapper,
            _mockLogger.Object,
            _mockOrderRepo.Object,
            _courtFileService,
            _mockConfiguration.Object,
            _mockJudgeService.Object,
            _mockBackgroundJobClient.Object,
            _mockHttpContextAccessor.Object,
            _mockJudicialClient.Object,
            new DeskOrderDetailsExtractor(),
            new CsoTextSanitizer(),
            _mockAntiVirusService.Object,
            _orderSubmittedAckNotification,
            _mockPdfPageEditor.Object,
            _mockAuthorizationService.Object);

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockJudicialClient
            .Setup(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()))
            .Returns(() => Task.CompletedTask);

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync(
            [
                new PersonSearchItem
                {
                    PersonId = order.JudgeId,
                    ParticipantId = order.OrderRequest.Referral.SentToPartId.GetValueOrDefault()
                }
            ]);

        var result = await orderService.SubmitOrder(order.Id);

        Assert.False(result.Succeeded);
        _mockJudicialClient
            .Verify(c =>
                c.SaveJudicialActionAsync(It.IsAny<Guid>(),
                It.IsAny<double>(),
                It.Is<JudicialAction>(ja =>
                    ja.Comment == "Desk order note. Registry \"must\" review cafes - today..."
                    && ja.OrderTerms.Count == 1
                    && ja.OrderTerms.First().Text == "Pay $50 - then file resume * exhibit"
                    && ja.OrderTerms.First().SequenceNumber == 1
                    && ja.OrderTerms.First().DisplaySortNumber == 1
                    && ja.Document.Length == 0
                )),
                Times.Never);
    }

    [Fact]
    public async Task SubmitSmallClaimsDeskOrder_ReturnsFailure_WhenSignedButNoDocumentData()
    {
        const string comment = "Desk order note";

        var order = CreateOrder();
        order.Signed = true;
        order.SubmitAttempts = 2;
        order.OrderRequest.Referral.CourtListTypeCd = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_SMALL_CLAIMS_TYPE;
        order.DocumentData = null;
        order.Status = OrderStatus.OrderMade;
        order.Comments = comment;
        SetupHttpContextWithGuid();

        var orderService = new OrderService(
            _cache,
            _mapper,
            _mockLogger.Object,
            _mockOrderRepo.Object,
            _courtFileService,
            _mockConfiguration.Object,
            _mockJudgeService.Object,
            _mockBackgroundJobClient.Object,
            _mockHttpContextAccessor.Object,
            _mockJudicialClient.Object,
            new DeskOrderDetailsExtractor(),
            new CsoTextSanitizer(),
            _mockAntiVirusService.Object,
            _orderSubmittedAckNotification,
            _mockPdfPageEditor.Object,
            _mockAuthorizationService.Object);

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockJudicialClient
            .Setup(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()))
            .Returns(() => Task.CompletedTask);

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync(
            [
                new PersonSearchItem
                {
                    PersonId = order.JudgeId,
                    ParticipantId = order.OrderRequest.Referral.SentToPartId.GetValueOrDefault()
                }
            ]);

        var result = await orderService.SubmitOrder(order.Id);

        Assert.False(result.Succeeded);
        _mockJudicialClient
            .Verify(c =>
                c.SaveJudicialActionAsync(It.IsAny<Guid>(),
                It.IsAny<double>(),
                It.Is<JudicialAction>(ja =>
                    ja.Comment == "Desk order note. Registry \"must\" review cafes - today..."
                    && ja.OrderTerms.Count == 1
                    && ja.OrderTerms.First().Text == "Pay $50 - then file resume * exhibit"
                    && ja.OrderTerms.First().SequenceNumber == 1
                    && ja.OrderTerms.First().DisplaySortNumber == 1
                    && ja.Document.Length == 0
                )),
                Times.Never);
    }


    [Fact]
    public async Task SubmitDeskOrder_ReturnsFailure_WhenStatusIsNotOrderMade()
    {
        var fakeComment = _faker.Lorem.Sentence();
        var fakeDirections = _faker.Lorem.Sentence();
        var fakeOrderTerm = _faker.Lorem.Sentence();

        var order = CreateOrder();
        order.SubmitAttempts = 2;
        order.OrderRequest.Referral.CourtListTypeCd = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE;
        order.SupportingDocumentData = _faker.Random.Bytes(32);
        order.Status = OrderStatus.Unapproved;
        order.Comments = fakeComment;
        SetupHttpContextWithGuid();

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockJudicialClient
            .Setup(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()))
            .Returns(() => Task.CompletedTask);

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync(
            [
                new PersonSearchItem
                {
                    PersonId = order.JudgeId,
                    ParticipantId = order.OrderRequest.Referral.SentToPartId.GetValueOrDefault()
                }
            ]);

        _mockDeskOrderDetailsExtractor.Setup(d => d.Extract(It.IsAny<Stream>()))
            .Returns(new DeskOrderDetailsDto
            {
                Directions = fakeDirections,
                OrderTerms = [new() { Text = fakeOrderTerm }],
            });

        var result = await _orderService.SubmitOrder(order.Id);

        Assert.False(result.Succeeded);
        _mockJudicialClient
            .Verify(c =>
                c.SaveJudicialActionAsync(It.IsAny<Guid>(),
                It.IsAny<double>(),
                It.Is<JudicialAction>(ja =>
                    ja.Comment == fakeComment
                    && ja.OrderTerms.Count == 0
                    && ja.Document.Length == 0
                )),
                Times.Never);
        _mockDeskOrderDetailsExtractor.Verify(d => d.Extract(It.IsAny<Stream>()), Times.Never);
        _mockCsoTextSanitizer.Verify(s => s.Sanitize(fakeDirections), Times.Never);
        _mockCsoTextSanitizer.Verify(s => s.Sanitize(fakeOrderTerm), Times.Never);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.Is<Order>(o => o.SubmitAttempts == 3)), Times.Once);
    }

    [Fact]
    public async Task SubmitOrder_RetainsSupportingDocumentAndPersistsError_WhenExtractionFails()
    {
        var supportingDocument = _faker.Random.Bytes(32);
        var order = SetupUnsignedFamilyDeskOrder(supportingDocument);
        _mockOrderRepo.Setup(r => r.UpdateAsync(It.IsAny<Order>())).Returns(Task.CompletedTask);
        _mockDeskOrderDetailsExtractor.Setup(d => d.Extract(It.IsAny<Stream>()))
            .Throws(new InvalidDataException("Private document content"));

        var result = await _orderService.SubmitOrder(order.Id);

        var failure = Assert.IsType<DeskOrderExtractionFailure>(result);
        var error = Assert.Single(failure.Errors);
        Assert.StartsWith("Could not extract Reasons for Rejection, Directions or Terms of Order from the Word desk order.", error);
        Assert.Contains("The order was not sent to CSO.", error);
        Assert.DoesNotContain("Private document content", error);
        _mockJudicialClient.Verify(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()), Times.Never);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.Is<Order>(o => o.SubmitStatus == SubmitStatus.Error
            && o.SubmitAttempts == 1 && o.SupportingDocumentData.SequenceEqual(supportingDocument))), Times.Once);
    }

    [Fact]
    public async Task SubmitOrder_ReturnsPersistenceFailure_WhenExtractionErrorStatusCannotBeSaved()
    {
        var order = SetupUnsignedFamilyDeskOrder(_faker.Random.Bytes(32));
        _mockDeskOrderDetailsExtractor.Setup(d => d.Extract(It.IsAny<Stream>()))
            .Throws(new DeskOrderExtractionException(DeskOrderExtractionError.InvalidSignatureMarker));
        _mockOrderRepo.Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .ThrowsAsync(new InvalidOperationException("Database unavailable"));

        var result = await _orderService.SubmitOrder(order.Id);

        Assert.False(result.Succeeded);
        Assert.IsNotType<DeskOrderExtractionFailure>(result);
        Assert.Equal("Error when updating data.", Assert.Single(result.Errors));
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.Is<Order>(o => o.SubmitStatus == SubmitStatus.Error)), Times.Once);
        _mockJudicialClient.Verify(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()), Times.Never);
    }

    [Theory]
    [InlineData("The supporting document is not a valid Word (.docx) document.", null)]
    [InlineData("The Word desk order is missing required sections or has them in the wrong order.", new[]
    {
        DeskOrderDetailsExtractor.DIRECTIONS_LABEL,
        DeskOrderDetailsExtractor.REJECTION_REASONS_LABEL,
        DeskOrderDetailsExtractor.ORDER_TERMS_LABEL,
        DeskOrderDetailsExtractor.SIGNATURE_TAG
    })]
    [InlineData("Could not extract Terms of Order because the signature marker is missing or invalid.", new[]
    {
        DeskOrderDetailsExtractor.REJECTION_REASONS_LABEL,
        DeskOrderDetailsExtractor.DIRECTIONS_LABEL,
        DeskOrderDetailsExtractor.ORDER_TERMS_LABEL
    })]
    public async Task SubmitOrder_ReturnsSpecificSafeDescription_WhenDeskOrderCannotBeExtracted(
        string expectedDescription, string[] sectionLabels)
    {
        byte[] supportingDocument = [0x00];
        if (sectionLabels is not null)
        {
            using var document = BuildDocxStream(body =>
            {
                foreach (var label in sectionLabels)
                {
                    body.AppendChild(ParagraphOf(label));
                }
            });
            supportingDocument = document.ToArray();
        }

        var order = SetupUnsignedFamilyDeskOrder(supportingDocument);
        _mockOrderRepo.Setup(r => r.UpdateAsync(It.IsAny<Order>())).Returns(Task.CompletedTask);
        var extractor = new DeskOrderDetailsExtractor();
        _mockDeskOrderDetailsExtractor.Setup(d => d.Extract(It.IsAny<Stream>()))
            .Returns((Stream stream) => extractor.Extract(stream));

        var result = await _orderService.SubmitOrder(order.Id);

        var failure = Assert.IsType<DeskOrderExtractionFailure>(result);
        var error = Assert.Single(failure.Errors);
        Assert.StartsWith(expectedDescription, error);
        Assert.Contains("The order was not sent to CSO.", error);
        Assert.EndsWith("Replace the supporting document and retry.", error);
    }

    [Fact]
    public async Task SubmitOrder_ReturnsFailure_WhenCsoSubmitFails()
    {
        var order = CreateOrder();
        order.SubmitAttempts = 2;
        SetupHttpContextWithGuid();

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync(order);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync([new PersonSearchItem { PersonId = order.JudgeId, ParticipantId = order.OrderRequest.Referral.SentToPartId }]);

        _mockJudicialClient
            .Setup(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()))
            .ThrowsAsync(new Exception("Private CSO response body"));

        var result = await _orderService.SubmitOrder(order.Id);

        Assert.False(result.Succeeded);
        _mockJudicialClient.Verify(c => c.SaveJudicialActionAsync(It.IsAny<Guid>(), It.IsAny<double>(), It.IsAny<JudicialAction>()), Times.Once);
        _mockJudgeService.Verify(d => d.GetJudges(null, null), Times.Once);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.Is<Order>(o => o.SubmitAttempts == 3)), Times.Once);
        Assert.IsNotType<DeskOrderExtractionFailure>(result);
        Assert.Equal("Failed to submit order to CSO.", Assert.Single(result.Errors));
    }

    #endregion

    #region GetOrderById Tests

    [Fact]
    public async Task GetOrderById_ReturnsNull_WhenOrderDoesNotExist()
    {
        var orderId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();
        var judgeId = _faker.Random.Int(1, 100);

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(orderId))
            .ReturnsAsync((Order)null);

        var result = await _orderService.GetOrderByIdAsync(orderId, judgeId);

        Assert.Null(result);
        _mockOrderRepo.Verify(r => r.GetByIdAsync(orderId), Times.Once);
    }

    [Fact]
    public async Task GetOrderById_ReturnsNull_WhenJudgeIdDoesNotMatch()
    {
        var order = CreateOrder();
        order.JudgeId = _faker.Random.Int(1, 100);
        var differentJudgeId = order.JudgeId + 1;

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(order.Id))
            .ReturnsAsync(order);

        var result = await _orderService.GetOrderByIdAsync(order.Id, differentJudgeId);

        Assert.Null(result);
        _mockOrderRepo.Verify(r => r.GetByIdAsync(order.Id), Times.Once);
    }

    [Fact]
    public async Task GetOrderById_ReturnsMappedOrder_WhenOrderExistsAndJudgeIdMatches()
    {
        var order = CreateOrder();
        var judgeId = order.JudgeId;

        _mockOrderRepo
            .Setup(r => r.GetByIdAsync(order.Id))
            .ReturnsAsync(order);

        var result = await _orderService.GetOrderByIdAsync(order.Id, judgeId);

        Assert.NotNull(result);
        Assert.Equal(order.Id, result.Id);
        _mockOrderRepo.Verify(r => r.GetByIdAsync(order.Id), Times.Once);
    }

    #endregion

    #region Helper Methods

    private Order SetupPendingDeskOrder(string courtListType = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE)
    {
        var order = CreateOrder();
        order.OrderRequest.Referral.CourtListTypeCd = courtListType;
        order.OrderRequest.Referral.PackageId = 42;
        order.OrderRequest.Referral.ReferredDocumentId = 43;
        SetupHttpContextWithJudge(order.JudgeId, active: true, hasEditorPermission: true);
        _mockOrderRepo.Setup(r => r.GetByIdAsync(order.Id)).ReturnsAsync(order);
        _mockOrderRepo.Setup(r => r.UpdateAsync(order)).Returns(Task.CompletedTask);
        _mockJudgeService.Setup(s => s.GetJudges(null, null))
            .ReturnsAsync([new PersonSearchItem { PersonId = order.JudgeId, ParticipantId = order.OrderRequest.Referral.SentToPartId }]);
        return order;
    }

    private void UseRealSanitizer()
    {
        var sanitizer = new CsoTextSanitizer();
        _mockCsoTextSanitizer.Setup(s => s.Sanitize(It.IsAny<string>()))
            .Returns((string text) => sanitizer.Sanitize(text));
    }

    private Task<IActionResult> ReviewThroughController(string orderId, OrderReviewDto review) =>
        new OrdersController(null, new OrderReviewDtoValidator(), null, null, _orderService).ReviewOrder(orderId, review);

    private void VerifySubmitJobs(string orderId, Times times) =>
        _mockBackgroundJobClient.Verify(c => c.Create(
            It.Is<Hangfire.Common.Job>(job => job.Type == typeof(SubmitOrderJob)
                && job.Args.Count == 1 && (string)job.Args[0] == orderId), It.IsAny<Hangfire.States.IState>()), times);

    private void AssertNoSubmissionSideEffects()
    {
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Never);
        _mockBackgroundJobClient.VerifyNoOtherCalls();
        _mockNotificationService.VerifyNoOtherCalls();
        _mockJudicialClient.VerifyNoOtherCalls();
    }

    private OrderRequestDto CreateValidOrderRequestDto()
    {
        return new OrderRequestDto
        {
            PhysicalFileId = _faker.Random.Int(1, 10000),
            CourtDivisionCd = _faker.PickRandom("R", "I"),
            CourtClassCd = _faker.PickRandom("A", "Y", "T", "F", "C", "M", "L"),
            CourtFileNo = _faker.Random.AlphaNumeric(10),
            Referral = new ReferralDto
            {
                SentToPartId = _faker.Random.Double(1, 1000),
                ReferredDocumentId = _faker.Random.Int(1, 1000)
            },
            PackageDocuments =
            [
                new()
                {
                    DocumentId = _faker.Random.Int(1, 1000),
                    DocumentTypeCd = _faker.Lorem.Word()
                }
            ]
        };
    }

    private Order SetupUnsignedFamilyDeskOrder(byte[] supportingDocument)
    {
        var order = CreateOrder(OrderStatus.OrderMade);
        order.OrderRequest.Referral.CourtListTypeCd = CourtListTypeDescriptor.PROVINCIAL_COURT_DESK_ORDER_FAMILY_LIST_TYPE;
        order.SupportingDocumentData = supportingDocument;
        order.SubmitStatus = SubmitStatus.Pending;
        SetupHttpContextWithGuid();

        _mockOrderRepo.Setup(r => r.GetByIdAsync(order.Id)).ReturnsAsync(order);
        _mockJudgeService
            .Setup(d => d.GetJudges(null, null))
            .ReturnsAsync([new PersonSearchItem { PersonId = order.JudgeId, ParticipantId = order.OrderRequest.Referral.SentToPartId }]);
        return order;
    }

    private Order CreateOrder(OrderStatus orderStatus = OrderStatus.Pending)
    {
        return new Order
        {
            Id = MongoDB.Bson.ObjectId.GenerateNewId().ToString(),
            OrderRequest = new OrderRequest
            {
                PhysicalFileId = _faker.Random.Int(1, 10000),
                CourtDivisionCd = _faker.PickRandom("R", "I"),
                CourtClassCd = _faker.PickRandom("A", "Y", "T", "F", "C", "M", "L"),
                CourtFileNo = _faker.Random.AlphaNumeric(10),
                Referral = new Referral
                {
                    SentToPartId = _faker.Random.Int(1, 1000),
                    ReferredDocumentId = _faker.Random.Int(1, 1000)
                },
                PackageDocuments =
                [
                    new()
                    {
                        DocumentId = _faker.Random.Int(1, 1000),
                        DocumentTypeCd = _faker.Lorem.Word()
                    }
                ]
            },
            Status = orderStatus,
            JudgeId = _faker.Random.Int(1, 100),
        };
    }

    private void SetupHttpContextWithJudge(int judgeId, bool active = false, bool hasEditorPermission = false)
    {
        var claims = new List<Claim>
        {
            new (Scv.Core.Helpers.CustomClaimTypes.JudgeId, judgeId.ToString()),
            new (Scv.Core.Helpers.CustomClaimTypes.UserId, _faker.Random.AlphaNumeric(10))
        };
        if (active)
        {
            claims.Add(new Claim(CustomClaimTypes.IsActive, "true"));
        }
        if (hasEditorPermission)
        {
            claims.Add(new Claim(CustomClaimTypes.Permission, Scv.Db.Models.Permission.USE_FAMILY_DESK_ORDER_EDITOR));
        }
        var identity = new ClaimsIdentity(claims, "TestAuthType");
        var claimsPrincipal = new ClaimsPrincipal(identity);

        var httpContext = new DefaultHttpContext
        {
            User = claimsPrincipal
        };

        _mockHttpContextAccessor
            .Setup(x => x.HttpContext)
            .Returns(httpContext);
    }

    private void SetupHttpContextWithGuid()
    {
        var guidBytes = Guid.NewGuid().ToByteArray();
        var base64Guid = Convert.ToBase64String(guidBytes);
        var claims = new List<Claim>
        {
            new (Scv.Core.Helpers.CustomClaimTypes.UserGuid, Guid.NewGuid().ToString()),
            new (Scv.Core.Helpers.CustomClaimTypes.ProvjudUserGuid, base64Guid)
        };
        var identity = new ClaimsIdentity(claims, "TestAuthType");
        var claimsPrincipal = new ClaimsPrincipal(identity);

        var httpContext = new DefaultHttpContext
        {
            User = claimsPrincipal
        };

        _mockHttpContextAccessor
            .Setup(x => x.HttpContext)
            .Returns(httpContext);
    }

    private static MemoryStream BuildDocxStream(Action<Body> configureBody)
    {
        var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document();
            var body = mainPart.Document.AppendChild(new Body());
            configureBody(body);
        }

        stream.Position = 0;
        return stream;
    }

    private static Paragraph ParagraphOf(string text) =>
        new(new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve }));

    private static SdtBlock SignatureSdt(string tagValue = "Insert Signature") =>
        new(
            new SdtProperties(new DocumentFormat.OpenXml.Wordprocessing.Tag { Val = tagValue }),
            new SdtContentBlock(new Paragraph(new Run(new Text("[signature]")))));

    #endregion
}
