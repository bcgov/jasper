using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Threading;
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
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Newtonsoft.Json.Linq;
using PCSSCommon.Models;
using Scv.Api.Documents;
using Scv.Api.Documents.Extractors;
using Scv.Api.Infrastructure.Mappings;
using Scv.Api.Services;
using Scv.Api.SignalR.Notifications;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models;
using Scv.Models.AccessControlManagement;
using Scv.Models.Order;
using Xunit;

namespace tests.api.Services;

public class OrderServiceTests : ServiceTestBase
{
    private readonly Faker _faker;
    private readonly Mock<IRepositoryBase<Order>> _mockOrderRepo;
    private readonly Mock<IUserService> _reassignmentUsers = new();
    private readonly Mock<IEmailTemplateService> _reassignmentEmails = new();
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
            _reassignmentUsers.Object,
            _reassignmentEmails.Object);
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
        _mockConfiguration.Setup(c => c.GetSection("SUPPORT_ACCOUNT")).Returns(Mock.Of<IConfigurationSection>(
            section => section.Value == "support@example.com"));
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

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ReassignOrder_LeavesOriginalRecipientUnsetAcrossRepeatedAssignmentsAndReturn(int reassignmentNotifications)
    {
        var order = CreateOrder();
        order.JudgeId = 99;
        order.SubmitStatus = SubmitStatus.Pending;
        order.OrderRequest.Referral.SentToPartId = 91;
        order.OrderRequest.Referral.SentToName = "Original Judge";
        order.Ent_Dtm = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var enteredUtc = order.Ent_Dtm;
        order.ReminderNotificationsSent = 2;
        order.ReassignmentNotificationsSent = reassignmentNotifications;
        order.SubmitAttempts = 1;
        order.Signed = true;
        var document = new byte[] { 1, 2, 3 };
        order.DocumentData = document;
        order.OrderRequest.Referral.PackageId = 321;
        SetReassignmentJudges(order);
        _mockOrderRepo.Setup(repo => repo.UpdateAsync(order)).Returns(Task.CompletedTask);

        var first = await _orderService.ReassignOrderAsync(order.Id, new(32101), null, CancellationToken.None);

        Assert.True(first.Succeeded);
        Assert.Equal(32101, first.Payload.JudgeId);
        Assert.Equal(481d, order.OrderRequest.Referral.SentToPartId);
        Assert.Equal("New Judge", order.OrderRequest.Referral.SentToName);
        Assert.Null(order.OriginalSentToPartId);
        Assert.Null(order.OriginalSentToName);

        var second = await _orderService.ReassignOrderAsync(order.Id, new(32102), null, CancellationToken.None);

        Assert.True(second.Succeeded);
        Assert.Equal(32102, order.JudgeId);
        Assert.Equal(482d, order.OrderRequest.Referral.SentToPartId);
        Assert.Equal("Final Judge", order.OrderRequest.Referral.SentToName);
        Assert.Null(order.OriginalSentToPartId);
        Assert.Null(order.OriginalSentToName);

        var returned = await _orderService.ReassignOrderAsync(order.Id, new(99), null, CancellationToken.None);

        Assert.True(returned.Succeeded);
        Assert.Equal(99, order.JudgeId);
        Assert.Equal(91d, order.OrderRequest.Referral.SentToPartId);
        Assert.Equal("Original Judge", order.OrderRequest.Referral.SentToName);
        Assert.Null(order.OriginalSentToPartId);
        Assert.Null(order.OriginalSentToName);
        Assert.Equal(SubmitStatus.Pending, order.SubmitStatus);
        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.Equal(2, order.ReminderNotificationsSent);
        Assert.Equal(reassignmentNotifications, order.ReassignmentNotificationsSent);
        Assert.Equal(enteredUtc, order.Ent_Dtm);
        Assert.Equal(1, order.SubmitAttempts);
        Assert.True(order.Signed);
        Assert.Same(document, order.DocumentData);
        Assert.Equal(321, order.OrderRequest.Referral.PackageId);
        _mockOrderRepo.Verify(repo => repo.UpdateAsync(order), Times.Exactly(3));
    }

    [Theory]
    [InlineData(91d, "Original Judge")]
    [InlineData(91d, null)]
    [InlineData(null, "Original Judge")]
    [InlineData(null, "")]
    [InlineData(null, " ")]
    [InlineData(null, " Original Judge ")]
    public async Task ReassignOrder_PreservesExistingHistoricalValues(double? originalPartId, string originalName)
    {
        var order = CreateOrder();
        order.SubmitStatus = SubmitStatus.Pending;
        order.OriginalSentToPartId = originalPartId;
        order.OriginalSentToName = originalName;
        order.OrderRequest.Referral.SentToPartId = 123;
        order.OrderRequest.Referral.SentToName = "Intermediate Judge";
        order.ReassignmentNotificationsSent = 1;
        SetReassignmentJudges(order);
        _mockOrderRepo.Setup(repo => repo.UpdateAsync(order)).Returns(Task.CompletedTask);

        var result = await _orderService.ReassignOrderAsync(order.Id, new(32101), null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(originalPartId, order.OriginalSentToPartId);
        Assert.Equal(originalName, order.OriginalSentToName);
        Assert.Equal(1, order.ReassignmentNotificationsSent);
    }

    [Theory]
    [InlineData("  Devin ", " Smith  ", "Devin Smith")]
    [InlineData("  Devin ", " ", "Devin")]
    [InlineData(null, " Smith ", "Smith")]
    [InlineData(" ", null, null)]
    public async Task ReassignOrder_UsesTheAuthenticatedJasperNameAfterPersistence(
        string firstName, string lastName, string expectedName)
    {
        const string administratorId = "authenticated-admin";
        var order = CreateOrder();
        order.SubmitStatus = SubmitStatus.Pending;
        SetReassignmentJudges(order);
        SetupHttpContextWithJudge(32102);
        var persistence = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockOrderRepo.Setup(repo => repo.UpdateAsync(order)).Returns(persistence.Task);
        _reassignmentUsers.Setup(service => service.GetByIdAsync(administratorId))
            .ReturnsAsync(new UserDto { FirstName = firstName, LastName = lastName, ADUsername = "directory-name" });
        _reassignmentUsers.Setup(service => service.GetByJudgeIdAsync(32101))
            .ReturnsAsync(new UserDto { FirstName = "New", LastName = "Judge", Email = "judge@example.com" });

        var assignment = _orderService.ReassignOrderAsync(order.Id, new(32101), administratorId, CancellationToken.None);
        _mockOrderRepo.Verify(repo => repo.UpdateAsync(order), Times.Once);
        _reassignmentUsers.VerifyNoOtherCalls();
        _reassignmentEmails.VerifyNoOtherCalls();
        persistence.SetResult(true);
        var result = await assignment;

        Assert.True(result.Succeeded);
        Assert.Equal(32101, result.Payload.JudgeId);
        Assert.Equal("New Judge", result.Payload.JudgeName);
        Assert.Equal(481d, order.OrderRequest.Referral.SentToPartId);
        Assert.Equal("New Judge", order.OrderRequest.Referral.SentToName);
        _reassignmentUsers.Verify(service => service.GetByIdAsync(administratorId), Times.Once);
        _reassignmentUsers.Verify(service => service.GetByJudgeIdAsync(32101), Times.Once);
        _reassignmentUsers.VerifyNoOtherCalls();
        _reassignmentEmails.Verify(service => service.SendEmailTemplateAsync(
            EmailTemplate.ORDER_MANUAL_REASSIGNMENT, "judge@example.com",
            It.Is<object>(data => JObject.FromObject(data).Value<string>("AdministratorName") == expectedName
                && JObject.FromObject(data).Value<string>("JudgeName") == "New Judge")), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReassignOrder_SucceedsAndUsesGenericNotificationWhenAdministratorLookupFails(bool lookupThrows)
    {
        const string administratorId = "authenticated-admin";
        var order = CreateOrder();
        order.SubmitStatus = SubmitStatus.Pending;
        SetReassignmentJudges(order);
        _mockOrderRepo.Setup(repo => repo.UpdateAsync(order)).Returns(Task.CompletedTask);
        _reassignmentUsers.Setup(service => service.GetByJudgeIdAsync(32101))
            .ReturnsAsync(new UserDto { Email = "judge@example.com" });
        var lookup = _reassignmentUsers.Setup(service => service.GetByIdAsync(administratorId));
        if (lookupThrows)
        {
            lookup.ThrowsAsync(new InvalidOperationException());
        }
        else
        {
            lookup.ReturnsAsync((UserDto)null);
        }

        var result = await _orderService.ReassignOrderAsync(order.Id, new(32101), administratorId, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(32101, order.JudgeId);
        _mockOrderRepo.Verify(repo => repo.UpdateAsync(order), Times.Once);
        _reassignmentEmails.Verify(service => service.SendEmailTemplateAsync(
            EmailTemplate.ORDER_MANUAL_REASSIGNMENT, "judge@example.com",
            It.Is<object>(data => JObject.FromObject(data).Value<string>("AdministratorName") == null)), Times.Once);
    }

    [Fact]
    public async Task ReassignOrder_SucceedsWhenNotificationDeliveryFails()
    {
        var order = CreateOrder();
        order.SubmitStatus = SubmitStatus.Pending;
        SetReassignmentJudges(order);
        _mockOrderRepo.Setup(repo => repo.UpdateAsync(order)).Returns(Task.CompletedTask);
        _reassignmentUsers.Setup(service => service.GetByJudgeIdAsync(32101))
            .ReturnsAsync(new UserDto { Email = "judge@example.com" });
        _reassignmentEmails.Setup(service => service.SendEmailTemplateAsync(
                EmailTemplate.ORDER_MANUAL_REASSIGNMENT, "judge@example.com", It.IsAny<object>()))
            .ThrowsAsync(new InvalidOperationException());

        var result = await _orderService.ReassignOrderAsync(order.Id, new(32101), null, CancellationToken.None);

        Assert.True(result.Succeeded);
        _mockOrderRepo.Verify(repo => repo.UpdateAsync(order), Times.Once);
        _reassignmentEmails.Verify(service => service.SendEmailTemplateAsync(
            EmailTemplate.ORDER_MANUAL_REASSIGNMENT, "judge@example.com", It.IsAny<object>()), Times.Once);
    }

    [Theory]
    [InlineData(OrderStatus.Approved, SubmitStatus.Pending, 32101)]
    [InlineData(OrderStatus.Unapproved, SubmitStatus.Pending, 32101)]
    [InlineData(OrderStatus.OrderMade, SubmitStatus.Pending, 32101)]
    [InlineData(OrderStatus.Pending, SubmitStatus.Sending, 32101)]
    [InlineData(OrderStatus.Pending, SubmitStatus.Submitted, 32101)]
    [InlineData(OrderStatus.Pending, SubmitStatus.Error, 32101)]
    [InlineData(OrderStatus.Pending, null, 32101)]
    [InlineData(OrderStatus.Pending, SubmitStatus.Pending, 99)]
    [InlineData(OrderStatus.Pending, SubmitStatus.Pending, 0)]
    public async Task ReassignOrder_RejectsIneligibleOrdersAndInvalidTargets(
        OrderStatus status, SubmitStatus? submitStatus, int target)
    {
        var order = CreateOrder(status);
        order.JudgeId = 99;
        order.SubmitStatus = submitStatus;
        if (status != OrderStatus.Pending)
        {
            order.ProcessedDate = DateTime.UtcNow;
        }
        SetReassignmentJudges(order);
        var result = await _orderService.ReassignOrderAsync(order.Id, new(target), null, CancellationToken.None);

        Assert.False(result.Succeeded);
        _mockOrderRepo.Verify(repo => repo.UpdateAsync(It.IsAny<Order>()), Times.Never);
        _reassignmentEmails.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReassignOrder_RejectsTargetAbsentFromRestrictedJudgeListing()
    {
        var order = CreateOrder();
        order.JudgeId = 99;
        order.SubmitStatus = SubmitStatus.Pending;
        SetReassignmentJudges(order);

        var result = await _orderService.ReassignOrderAsync(order.Id, new(32103), null, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("Select a valid active judge.", Assert.Single(result.Errors));
        _mockJudgeService.Verify(service => service.GetJudges(
            It.Is<List<string>>(codes => MatchesReassignmentPositionCodes(codes)), null), Times.Once);
        _mockOrderRepo.Verify(repo => repo.UpdateAsync(It.IsAny<Order>()), Times.Never);
        _reassignmentEmails.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReassignOrder_ReportsAnUnavailableListingWithoutSaving()
    {
        var order = CreateOrder();
        order.SubmitStatus = SubmitStatus.Pending;
        _mockOrderRepo.Setup(repo => repo.GetByIdAsync(order.Id)).ReturnsAsync(order);
        _mockJudgeService.Setup(service => service.GetJudges(
            It.Is<List<string>>(codes => MatchesReassignmentPositionCodes(codes)), null))
            .ThrowsAsync(new InvalidOperationException());

        var unavailable = await _orderService.ReassignOrderAsync(order.Id, new(32101), null, CancellationToken.None);

        Assert.Equal("The active judge listing is unavailable.", Assert.Single(unavailable.Errors));
        _mockJudgeService.Verify(service => service.GetJudges(
            It.Is<List<string>>(codes => MatchesReassignmentPositionCodes(codes)), null), Times.Once);
        _mockOrderRepo.Verify(repo => repo.UpdateAsync(It.IsAny<Order>()), Times.Never);
        _reassignmentEmails.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReassignOrder_DoesNotNotifyWhenSavingFails()
    {
        var order = CreateOrder();
        order.SubmitStatus = SubmitStatus.Pending;
        SetReassignmentJudges(order);
        _mockOrderRepo.Setup(repo => repo.UpdateAsync(order)).ThrowsAsync(new InvalidOperationException());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _orderService.ReassignOrderAsync(order.Id, new(32101), "authenticated-admin", CancellationToken.None));

        _reassignmentEmails.VerifyNoOtherCalls();
        _reassignmentUsers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReassignmentJudgeOptions_OnlyFetchEmailsForEligibleJudgesWithDuplicateNames()
    {
        _mockJudgeService.Setup(service => service.GetJudges(
            It.Is<List<string>>(codes => MatchesReassignmentPositionCodes(codes)), null)).ReturnsAsync(
        [
            new PersonSearchItem { PersonId = 32101, ParticipantId = 481, FirstName = "Alexander", LastName = "Smith", FullName = "Alex Smith" },
            new PersonSearchItem { PersonId = 32102, ParticipantId = 482, FirstName = "Alexandra", LastName = "Smith", FullName = "Alex Smith" },
            new PersonSearchItem { PersonId = 32103, ParticipantId = null, FirstName = "Alex", LastName = "Smith", FullName = "Alex Smith" },
            new PersonSearchItem { PersonId = 32104, ParticipantId = 483, FirstName = " ", FullName = "Alex Smith" },
            new PersonSearchItem { PersonId = 32105, ParticipantId = 484, FirstName = "Jane", LastName = "Adams", FullName = "Adams, Jane" },
            new PersonSearchItem { PersonId = 32106, ParticipantId = 485, FirstName = "Alex", LastName = "Smith" }
        ]);
        _reassignmentUsers.Setup(service => service.GetJudgeEmailsAsync(
                It.Is<int[]>(ids => ids.SequenceEqual(new[] { 32101, 32102, 32106 }))))
            .ReturnsAsync(new Dictionary<int, string> { [32101] = "one@example.com", [32102] = "two@example.com" });

        var result = await _orderService.GetReassignmentJudgesAsync(CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { 32101, 32102, 32105, 32106 }, result.Payload.Select(judge => judge.JudgeId));
        Assert.Equal(new[] { "Alex Smith", "Alex Smith", "Adams, Jane", "Alex Smith" },
            result.Payload.Select(judge => judge.DisplayName));
        Assert.Equal(new[] { "one@example.com", "two@example.com", null, null }, result.Payload.Select(judge => judge.Email));
        _mockJudgeService.Verify(service => service.GetJudges(
            It.Is<List<string>>(codes => MatchesReassignmentPositionCodes(codes)), null), Times.Once);
        _reassignmentUsers.Verify(service => service.GetJudgeEmailsAsync(It.IsAny<int[]>()), Times.Once);
        _reassignmentUsers.VerifyNoOtherCalls();
        _mockOrderRepo.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReassignmentJudgeOptions_PreservesListingOrderAndSkipsEmailsForUniqueDisplayNames()
    {
        _mockJudgeService.Setup(service => service.GetJudges(
            It.Is<List<string>>(codes => MatchesReassignmentPositionCodes(codes)), null)).ReturnsAsync(
        [
            new PersonSearchItem { PersonId = 32101, ParticipantId = 481, FirstName = " Zoe", LastName = "Young " },
            new PersonSearchItem { PersonId = 32102, ParticipantId = 482, FirstName = "Alice", LastName = "West", FullName = "" },
            new PersonSearchItem { PersonId = 32103, ParticipantId = 483, FirstName = "Mika", LastName = "Green", FullName = "   " },
            new PersonSearchItem { PersonId = 32104, ParticipantId = 484, FirstName = "John", LastName = "Smith", FullName = " Smith, JA " },
            new PersonSearchItem { PersonId = 32105, ParticipantId = 485, FirstName = "John", LastName = "Smith", FullName = "Smith, John" }
        ]);

        var result = await _orderService.GetReassignmentJudgesAsync(CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { 32101, 32102, 32103, 32104, 32105 }, result.Payload.Select(judge => judge.JudgeId));
        Assert.Equal(new[] { "Zoe Young", "Alice West", "Mika Green", "Smith, JA", "Smith, John" },
            result.Payload.Select(judge => judge.DisplayName));
        Assert.All(result.Payload, judge => Assert.Null(judge.Email));
        _reassignmentUsers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReassignmentJudgeOptions_CollapsesDisplayNameVariantsButExcludesAmbiguousParticipants()
    {
        _mockJudgeService.Setup(service => service.GetJudges(
            It.Is<List<string>>(codes => MatchesReassignmentPositionCodes(codes)), null)).ReturnsAsync(
        [
            new PersonSearchItem { PersonId = 32101, ParticipantId = 481, FirstName = "John", LastName = "Smith", FullName = "Smith, JA" },
            new PersonSearchItem { PersonId = 32101, ParticipantId = 481, FirstName = "John", LastName = "Smith", FullName = "Smith, John" },
            new PersonSearchItem { PersonId = 32102, ParticipantId = 482, FirstName = "Jane", LastName = "West", FullName = "West, Jane" },
            new PersonSearchItem { PersonId = 32102, ParticipantId = 483, FirstName = "Jane", LastName = "West", FullName = "West, Jane" }
        ]);

        var result = await _orderService.GetReassignmentJudgesAsync(CancellationToken.None);

        Assert.True(result.Succeeded);
        var judge = Assert.Single(result.Payload);
        Assert.Equal(32101, judge.JudgeId);
        Assert.Equal("Smith, JA", judge.DisplayName);
        _reassignmentUsers.VerifyNoOtherCalls();
    }

    private void SetReassignmentJudges(Order order)
    {
        _mockOrderRepo.Setup(repo => repo.GetByIdAsync(order.Id)).ReturnsAsync(order);
        _mockJudgeService.Setup(service => service.GetJudges(
            It.Is<List<string>>(codes => MatchesReassignmentPositionCodes(codes)), null)).ReturnsAsync(
        [
            new PersonSearchItem { PersonId = 99, ParticipantId = 91, FirstName = "Original", LastName = "Judge" },
            new PersonSearchItem { PersonId = 32101, ParticipantId = 481, FirstName = "New", LastName = "Judge", FullName = "Judge, New" },
            new PersonSearchItem { PersonId = 32102, ParticipantId = 482, FirstName = "Final", LastName = "Judge" }
        ]);
    }

    private static bool MatchesReassignmentPositionCodes(List<string> codes) =>
        codes is not null && codes.SequenceEqual(
        [
            JudgeService.CHIEF_JUDGE,
            JudgeService.ASSOC_CHIEF_JUDGE,
            JudgeService.REGIONAL_ADMIN_JUDGE,
            JudgeService.PUISNE_JUDGE,
            JudgeService.SENIOR_JUDGE
        ]);

    [Theory]
    [InlineData(OrderStatus.Pending, SubmitStatus.Pending, false, false)]
    [InlineData(OrderStatus.Approved, SubmitStatus.Submitted, true, true)]
    [InlineData(OrderStatus.Unapproved, SubmitStatus.Error, false, false)]
    [InlineData(OrderStatus.OrderMade, null, true, false)]
    public async Task AdministrativeDeletionDeletesOnlyTheRequestedOrderRegardlessOfState(
        OrderStatus status, SubmitStatus? submitStatus, bool signed, bool previouslyReassigned)
    {
        const string administratorId = "abcdef0123456789abcdef02";
        var order = new Order
        {
            Status = status,
            SubmitStatus = submitStatus,
            Signed = signed,
            ProcessedDate = signed ? DateTime.UtcNow : null,
            OriginalSentToPartId = previouslyReassigned ? 12 : null,
            ReassignmentNotificationsSent = previouslyReassigned ? 1 : 0,
            OrderRequest = previouslyReassigned ? new OrderRequest { Referral = new Referral() } : null,
            SupportingDocumentData = [1, 2, 3]
        };
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockOrderRepo.Setup(repo => repo.GetByIdAsync(order.Id)).ReturnsAsync(order);
        _mockOrderRepo.Setup(repo => repo.DeleteAsync(order)).Returns(save.Task);
        _cache.Add(_orderService.CacheName, "cached");

        var deletion = _orderService.DeleteAdminOrderAsync(order.Id.ToUpperInvariant(), administratorId, CancellationToken.None);

        Assert.False(deletion.IsCompleted);
        Assert.Equal("cached", _cache.Get<string>(_orderService.CacheName));
        _mockLogger.VerifyNoOtherCalls();
        save.SetResult();

        Assert.True(await deletion);
        Assert.Null(_cache.Get<string>(_orderService.CacheName));
        _mockOrderRepo.Verify(repo => repo.GetByIdAsync(order.Id), Times.Once);
        _mockOrderRepo.Verify(repo => repo.DeleteAsync(order), Times.Once);
        _mockOrderRepo.VerifyNoOtherCalls();
        _mockLogger.Verify(logger => logger.Log(LogLevel.Information, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => HasDeletionLogProperties(state, order.Id, administratorId)),
            null, It.IsAny<Func<It.IsAnyType, Exception, string>>()), Times.Once);
        _mockJudgeService.VerifyNoOtherCalls();
        _reassignmentUsers.VerifyNoOtherCalls();
        _reassignmentEmails.VerifyNoOtherCalls();
        _mockJudicialClient.VerifyNoOtherCalls();
        _mockBackgroundJobClient.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdministrativeDeletionDoesNotLogSuccessOrInvalidateCacheWhenMissingOrFailed(bool exists)
    {
        var order = new Order();
        _cache.Add(_orderService.CacheName, "cached");
        _mockOrderRepo.Setup(repo => repo.GetByIdAsync(order.Id)).ReturnsAsync(exists ? order : null);
        if (exists)
        {
            _mockOrderRepo.Setup(repo => repo.DeleteAsync(order)).ThrowsAsync(new DbUpdateException());
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                _orderService.DeleteAdminOrderAsync(order.Id, "administrator", CancellationToken.None));
        }
        else
        {
            Assert.False(await _orderService.DeleteAdminOrderAsync(order.Id, "administrator", CancellationToken.None));
        }

        _mockOrderRepo.Verify(repo => repo.GetByIdAsync(order.Id), Times.Once);
        _mockOrderRepo.Verify(repo => repo.DeleteAsync(order), exists ? Times.Once() : Times.Never());
        _mockOrderRepo.VerifyNoOtherCalls();
        _mockLogger.VerifyNoOtherCalls();
        Assert.Equal("cached", _cache.Get<string>(_orderService.CacheName));
    }

    private static bool HasDeletionLogProperties(object state, string orderId, string administratorId) =>
        state is IEnumerable<KeyValuePair<string, object>> properties
        && properties.Contains(new("OrderId", orderId))
        && properties.Contains(new("AdministratorId", administratorId));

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
            _reassignmentUsers.Object,
            _reassignmentEmails.Object);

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
            _reassignmentUsers.Object,
            _reassignmentEmails.Object);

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
            _reassignmentUsers.Object,
            _reassignmentEmails.Object);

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

    private void SetupHttpContextWithJudge(int judgeId)
    {
        var claims = new List<Claim>
        {
            new (Scv.Core.Helpers.CustomClaimTypes.JudgeId, judgeId.ToString()),
            new (Scv.Core.Helpers.CustomClaimTypes.UserId, _faker.Random.AlphaNumeric(10))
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
