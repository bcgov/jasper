using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Bogus;
using LazyCache;
using MapsterMapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using PCSSCommon.Models;
using Scv.Api.Infrastructure.Options;
using Scv.Api.Jobs;
using Scv.Api.Services;
using Scv.Core.Helpers;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models.AccessControlManagement;
using Scv.Models.Order;
using tests.api.Services;
using Xunit;

namespace tests.api.Jobs;

public class OrderReminderJobTests : ServiceTestBase
{
    private readonly Faker _faker;
    private readonly Mock<ILogger<OrderReminderJob>> _logger;
    private readonly Mock<IAppCache> _mockCache;
    private readonly Mock<IMapper> _mockMapper;
    private readonly Mock<IRepositoryBase<Order>> _mockOrderRepo;
    private readonly Mock<IJudgeService> _mockJudgeService;
    private readonly Mock<IEmailTemplateService> _mockEmailTemplateService;
    private readonly Mock<IUserService> _mockUserService;
    private readonly Mock<IConfiguration> _mockConfiguration;
    private readonly Mock<ILocationService> _mockLocationService;
    private readonly IOptions<JobsOrderReminderOptions> _options;
    private readonly OrderReminderJob _job;

    public OrderReminderJobTests()
    {
        _faker = new Faker();
        _logger = new Mock<ILogger<OrderReminderJob>>();
        _mockCache = new Mock<IAppCache>();
        _mockMapper = new Mock<IMapper>();
        _mockOrderRepo = new Mock<IRepositoryBase<Order>>();
        _mockJudgeService = new Mock<IJudgeService>();
        _mockEmailTemplateService = new Mock<IEmailTemplateService>();
        _mockUserService = new Mock<IUserService>();
        _mockConfiguration = new Mock<IConfiguration>();
        _mockLocationService = new Mock<ILocationService>();

        _options = Options.Create(new JobsOrderReminderOptions
        {
            CronSchedule = "0 0 * * *",
        });

        _job = new OrderReminderJob(
            _mockConfiguration.Object,
            _mockCache.Object,
            _mockMapper.Object,
            _logger.Object,
            _mockOrderRepo.Object,
            _mockJudgeService.Object,
            _mockEmailTemplateService.Object,
            _mockUserService.Object,
            _options,
            _mockLocationService.Object
        );

        SetupLocations();
    }

    private static Scv.Models.Location.Location CreateLocation(string locationId, string regionCd)
    {
        var location = Scv.Models.Location.Location.Create("Test Location", "TL", locationId, true, []);
        location.RegionCd = regionCd;
        return location;
    }

    private void SetupLocations(string homeLocationId = "123", string regionCd = "1")
    {
        var homeLocation = CreateLocation(homeLocationId, regionCd);
        var otherLocation = CreateLocation("999", regionCd);

        _mockLocationService
            .Setup(l => l.GetLocationByLocationIdAsync(homeLocationId))
            .ReturnsAsync(homeLocation);

        _mockLocationService
            .Setup(l => l.GetLocationsByRegionCodeAsync(regionCd))
            .ReturnsAsync([homeLocation, otherLocation]);
    }

    private Order CreateTestOrder(int judgeId, double participantId, DateTime entryDate, string priorityType = "High")
    {
        return new Order
        {
            Id = _faker.Random.Guid().ToString(),
            JudgeId = judgeId,
            Status = OrderStatus.Pending,
            SubmitStatus = SubmitStatus.Pending,
            Ent_Dtm = entryDate,
            ReminderNotificationsSent = 0,
            ReassignmentNotificationsSent = 0,
            OrderRequest = new OrderRequest
            {
                CourtFileNo = _faker.Random.AlphaNumeric(10),
                CourtLocationDesc = _faker.Address.City(),
                Referral = new Referral
                {
                    SentToPartId = participantId,
                    SentToName = "Test Judge",
                    PriorityType = priorityType
                }
            }
        };
    }

    private Scv.Models.Person CreateTestJudge(int judgeId)
    {
        return new Scv.Models.Person
        {
            Id = judgeId,
            UserId = _faker.Random.Int(),
            HomeLocationId = 123,
            Names =
            [
                new()
                {
                    FirstName = _faker.Name.FirstName(),
                    LastName = _faker.Name.LastName()
                }
            ]
        };
    }

    private PersonSearchItem CreateTestRAJ(int rajId, double participantId)
    {
        return new PersonSearchItem
        {
            PersonId = rajId,
            UserId = _faker.Random.Int(),
            ParticipantId = participantId,
            FirstName = _faker.Name.FirstName(),
            LastName = _faker.Name.LastName(),
            PositionCode = "RAJ",
            FullName = "RAJ Test"
        };
    }

    private UserDto CreateTestUser(int judgeId, string email)
    {
        return new UserDto
        {
            JudgeId = judgeId,
            Email = email,
            FirstName = _faker.Name.FirstName(),
            LastName = _faker.Name.LastName()
        };
    }

    #region Execute Tests

    [Fact]
    public async Task Execute_NoUnresolvedOrders_LogsAndReturns()
    {
        SetupConfiguration("5", "10");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([]);

        await _job.Execute();

        _mockOrderRepo.Verify(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()), Times.Once);
        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()),
            Times.Never
        );
    }

    private void SetupConfiguration(string reminderDays, string reassignmentDays, string maxReminders = "1", string maxReassignments = "1", string supportAccount = "support@example.com")
    {
        var reminderSection = new Mock<IConfigurationSection>();
        reminderSection.Setup(s => s.Value).Returns(reminderDays);

        var reassignmentSection = new Mock<IConfigurationSection>();
        reassignmentSection.Setup(s => s.Value).Returns(reassignmentDays);

        var maxRemindersSection = new Mock<IConfigurationSection>();
        maxRemindersSection.Setup(s => s.Value).Returns(maxReminders);

        var maxReassignmentsSection = new Mock<IConfigurationSection>();
        maxReassignmentsSection.Setup(s => s.Value).Returns(maxReassignments);

        var supportAccountSection = new Mock<IConfigurationSection>();
        supportAccountSection.Setup(s => s.Value).Returns(supportAccount);

        _mockConfiguration
            .Setup(c => c.GetSection("ORDER_REMINDER_THRESHOLD_DAYS"))
            .Returns(reminderSection.Object);

        _mockConfiguration
            .Setup(c => c.GetSection("ORDER_REASSIGNMENT_THRESHOLD_DAYS"))
            .Returns(reassignmentSection.Object);

        _mockConfiguration
            .Setup(c => c.GetSection("ORDER_MAX_REMINDER_NOTIFICATIONS"))
            .Returns(maxRemindersSection.Object);

        _mockConfiguration
            .Setup(c => c.GetSection("ORDER_MAX_REASSIGNMENT_NOTIFICATIONS"))
            .Returns(maxReassignmentsSection.Object);

        _mockConfiguration
            .Setup(c => c.GetSection("SUPPORT_ACCOUNT"))
            .Returns(supportAccountSection.Object);
    }

    [Fact]
    public async Task Execute_WithReminderOrders_SendsReminders()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var participantId = 123.45;
        var reminderDate = BcTimeZone.Now.AddDays(-6); // Past reminder threshold (5 days)
        var order = CreateTestOrder(judgeId, participantId, reminderDate);
        var judge = CreateTestJudge(judgeId);
        var user = CreateTestUser(judgeId, "judge@example.com");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(judgeId))
            .ReturnsAsync(user);

        _mockEmailTemplateService
            .Setup(e => e.SendEmailTemplateAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>()))
            .Returns(Task.CompletedTask);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        await _job.Execute();

        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(
                EmailTemplate.ORDER_REMINDER,
                user.Email,
                It.Is<object>(obj =>
                    obj.GetType().GetProperty("JudgeName") != null &&
                    obj.GetType().GetProperty("CaseFileNumber") != null &&
                    obj.GetType().GetProperty("DateReceived") != null &&
                    obj.GetType().GetProperty("LocationName") != null &&
                    obj.GetType().GetProperty("PriorityTypeDesc") != null &&
                    obj.GetType().GetProperty("IsPriority") != null &&
                    obj.GetType().GetProperty("SupportAccount") != null
                )),
            Times.Once
        );

        _mockOrderRepo.Verify(
            r => r.UpdateAsync(It.Is<Order>(o => o.ReminderNotificationsSent == 1)),
            Times.Once
        );
    }

    [Fact]
    public async Task Execute_WithReassignmentOrders_ReassignsToRAJ()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var participantId = 123.45;
        var rajId = 201;
        var rajPartId = 123.46;
        var reassignmentDate = BcTimeZone.Now.AddDays(-11);
        var order = CreateTestOrder(judgeId, participantId, reassignmentDate);
        var judge = CreateTestJudge(judgeId);
        var raj = CreateTestRAJ(rajId, rajPartId);
        var rajUser = CreateTestUser(rajId, "raj@example.com");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockJudgeService
            .Setup(j => j.GetJudges(
                It.Is<List<string>>(l => l.Contains("RAJ")),
                It.Is<List<string>>(l => l.Contains("123"))))
            .ReturnsAsync([raj]);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(rajId))
            .ReturnsAsync(rajUser);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockEmailTemplateService
            .Setup(e => e.SendEmailTemplateAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>()))
            .Returns(Task.CompletedTask);

        await _job.Execute();

        _mockOrderRepo.Verify(
            r => r.UpdateAsync(It.Is<Order>(o =>
                o.OrderRequest.Referral.SentToPartId == rajPartId &&
                o.OrderRequest.Referral.SentToName == $"{raj.FirstName} {raj.LastName}".Trim())),
            Times.AtLeastOnce
        );

        _mockOrderRepo.Verify(
            r => r.UpdateAsync(It.IsAny<Order>()),
            Times.AtLeast(2)
        );

        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(
                "Order Reassignment",
                rajUser.Email,
                It.IsAny<object>()),
            Times.Once
        );
    }

    [Fact]
    public async Task Execute_UsesDefaultThresholds_WhenConfigurationMissing()
    {
        var judgeId = 101;
        var participantId = 123.45;
        var reminderDate = BcTimeZone.Now.AddDays(-6);
        var order = CreateTestOrder(judgeId, participantId, reminderDate);

        // Setup config to return null/empty strings to trigger the default behavior in TryParse
        SetupConfiguration(null, null);

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        await Assert.ThrowsAsync<Scv.Core.Exceptions.ConfigurationException>(async () =>
        {
            await _job.Execute();
        });
    }

    [Fact]
    public async Task Execute_SendsSecondReminder_WhenOrderIs9DaysOldAndOneReminderAlreadySent()
    {
        SetupConfiguration("5", "10", maxReminders: "2");

        var judgeId = _faker.Random.Int(min: 1, max: 10);
        var participantId = _faker.Random.Double();
        var entryDate = BcTimeZone.Now.Date.AddDays(-9);
        var order = CreateTestOrder(judgeId, participantId, entryDate);
        order.ReminderNotificationsSent = 1;

        var judge = CreateTestJudge(judgeId);
        var user = CreateTestUser(judgeId, _faker.Person.Email);

        _mockOrderRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);
        _mockJudgeService.Setup(j => j.GetJudge(judgeId)).ReturnsAsync(judge);
        _mockUserService.Setup(u => u.GetByJudgeIdAsync(judgeId)).ReturnsAsync(user);
        _mockEmailTemplateService.Setup(e => e.SendEmailTemplateAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()))
            .Returns(Task.CompletedTask);
        _mockOrderRepo.Setup(r => r.UpdateAsync(It.IsAny<Order>())).Returns(Task.CompletedTask);

        await _job.Execute();

        _mockEmailTemplateService.Verify(e => e.SendEmailTemplateAsync(
            EmailTemplate.ORDER_REMINDER, user.Email, It.IsAny<object>()), Times.Once);
        _mockOrderRepo.Verify(
            r => r.UpdateAsync(It.Is<Order>(o => o.ReminderNotificationsSent == 2)),
            Times.Once);
    }

    [Fact]
    public async Task Execute_DoesNotSendReminder_WhenOrderIs9DaysOldButNoReminderYetSent()
    {
        SetupConfiguration("5", "10", maxReminders: "2");

        var judgeId = _faker.Random.Int(min: 1, max: 10);
        var participantId = _faker.Random.Double();
        var entryDate = BcTimeZone.Now.Date.AddDays(-9);
        var order = CreateTestOrder(judgeId, participantId, entryDate);
        order.ReminderNotificationsSent = 0;

        _mockOrderRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        await _job.Execute();

        _mockJudgeService.Verify(j => j.GetJudge(It.IsAny<int>()), Times.Never);
        _mockEmailTemplateService.Verify(e => e.SendEmailTemplateAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()), Times.Never);
    }

    [Fact]
    public async Task Execute_DoesNotSendReminder_WhenOrderIn1stWindowButReminderAlreadySent()
    {
        SetupConfiguration("5", "10", maxReminders: "2");

        var judgeId = _faker.Random.Int(min: 1, max: 10);
        var participantId = _faker.Random.Double();
        var entryDate = BcTimeZone.Now.Date.AddDays(-6);
        var order = CreateTestOrder(judgeId, participantId, entryDate);
        order.ReminderNotificationsSent = 1;

        _mockOrderRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        await _job.Execute();

        _mockEmailTemplateService.Verify(e => e.SendEmailTemplateAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()), Times.Never);
    }

    [Fact]
    public async Task Execute_DoesNotSendReminder_ForOrdersPastReassignmentThreshold()
    {
        SetupConfiguration("5", "10", maxReminders: "2");

        var judgeId = _faker.Random.Int(min: 1, max: 10);
        var participantId = _faker.Random.Double();
        var entryDate = BcTimeZone.Now.Date.AddDays(-11);
        var order = CreateTestOrder(judgeId, participantId, entryDate);
        order.ReminderNotificationsSent = 0;

        var judge = CreateTestJudge(judgeId);

        _mockOrderRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);
        _mockJudgeService.Setup(j => j.GetJudge(judgeId)).ReturnsAsync(judge);
        _mockJudgeService.Setup(j => j.GetJudges(It.IsAny<List<string>>(), It.IsAny<List<string>>()))
            .ReturnsAsync([]);

        await _job.Execute();

        _mockEmailTemplateService.Verify(e => e.SendEmailTemplateAsync(
            EmailTemplate.ORDER_REMINDER, It.IsAny<string>(), It.IsAny<object>()), Times.Never);
    }

    [Fact]
    public async Task Execute_DoesNotSendReminder_WhenOrderIsYoungerThanReminderThreshold()
    {
        SetupConfiguration("5", "10", maxReminders: "2");

        var order = CreateTestOrder(_faker.Random.Int(min: 1, max: 10), _faker.Random.Double(), BcTimeZone.Now.Date.AddDays(-4));
        _mockOrderRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        await _job.Execute();

        _mockJudgeService.Verify(j => j.GetJudge(It.IsAny<int>()), Times.Never);
        _mockEmailTemplateService.Verify(e => e.SendEmailTemplateAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()), Times.Never);
    }

    #endregion

    #region SendReminderToJudge Tests

    [Fact]
    public async Task Execute_SendReminder_SkipsWhenNoJudgeAssigned()
    {
        SetupConfiguration("5", "10");

        var reminderDate = BcTimeZone.Now.AddDays(-6);
        var participantId = 123.45;
        var order = CreateTestOrder(101, participantId, reminderDate);
        order.JudgeId = 0; // No judge assigned
        order.OrderRequest.Referral.SentToPartId = null;

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        await _job.Execute();

        _mockJudgeService.Verify(j => j.GetJudge(It.IsAny<int>()), Times.Never);
        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_SendReminder_SkipsWhenJudgeNotFound()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var participantId = 123.45;
        var reminderDate = BcTimeZone.Now.AddDays(-6);
        var order = CreateTestOrder(judgeId, participantId, reminderDate);

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync((Scv.Models.Person)null);

        await _job.Execute();

        _mockUserService.Verify(u => u.GetByJudgeIdAsync(It.IsAny<int>()), Times.Never);
        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_SendReminder_SkipsWhenUserNotFound()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var participantId = 123.45;
        var reminderDate = BcTimeZone.Now.AddDays(-6);
        var order = CreateTestOrder(judgeId, participantId, reminderDate);
        var judge = CreateTestJudge(judgeId);

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(judgeId))
            .ReturnsAsync((UserDto)null);

        await _job.Execute();

        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_SendReminder_SkipsWhenUserHasNoEmail()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var participantId = 123.45;
        var reminderDate = BcTimeZone.Now.AddDays(-6);
        var order = CreateTestOrder(judgeId, participantId, reminderDate);
        var judge = CreateTestJudge(judgeId);
        var user = CreateTestUser(judgeId, null); // No email

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(judgeId))
            .ReturnsAsync(user);

        await _job.Execute();

        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_SendReminder_IncludesCorrectEmailData()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var reminderDate = BcTimeZone.Now.AddDays(-6);
        var expectedPriority = "Protection Orders";
        var expectedCaseNumber = "TEST-123";
        var expectedLocation = "Test City";

        var participantId = 123.45;
        var order = CreateTestOrder(judgeId, participantId, reminderDate, PriorityTypeDescriptor.PROTECTION_ORDER_TYPE);
        order.OrderRequest.CourtFileNo = expectedCaseNumber;
        order.OrderRequest.CourtLocationDesc = expectedLocation;

        var judge = CreateTestJudge(judgeId);
        var expectedJudgeName = $"{judge.Names[0].FirstName} {judge.Names[0].LastName}".Trim();
        var user = CreateTestUser(judgeId, "judge@example.com");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(judgeId))
            .ReturnsAsync(user);

        object capturedEmailData = null;
        _mockEmailTemplateService
            .Setup(e => e.SendEmailTemplateAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>()))
            .Callback<string, string, object>((template, email, data) => capturedEmailData = data)
            .Returns(Task.CompletedTask);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        await _job.Execute();

        Assert.NotNull(capturedEmailData);
        var dataType = capturedEmailData.GetType();

        var judgeNameProp = dataType.GetProperty("JudgeName");
        var caseFileNumberProp = dataType.GetProperty("CaseFileNumber");
        var dateReceivedProp = dataType.GetProperty("DateReceived");
        var locationNameProp = dataType.GetProperty("LocationName");
        var isPriorityProp = dataType.GetProperty("IsPriority");
        var priorityTypeDescProp = dataType.GetProperty("PriorityTypeDesc");
        var supportAccountProp = dataType.GetProperty("SupportAccount");

        Assert.Equal(expectedJudgeName, judgeNameProp?.GetValue(capturedEmailData));
        Assert.Equal(expectedCaseNumber, caseFileNumberProp?.GetValue(capturedEmailData));
        Assert.Equal(expectedLocation, locationNameProp?.GetValue(capturedEmailData));
        Assert.True((bool)(isPriorityProp?.GetValue(capturedEmailData)));
        Assert.Equal(expectedPriority, priorityTypeDescProp?.GetValue(capturedEmailData));
        Assert.NotNull(dateReceivedProp?.GetValue(capturedEmailData));
        Assert.NotNull(supportAccountProp?.GetValue(capturedEmailData));
    }

    #endregion

    #region ReassignOrderToRAJ Tests

    [Fact]
    public async Task Execute_ReassignOrder_SkipsWhenNoRAJFound()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var participantId = 123.45;
        var reassignmentDate = BcTimeZone.Now.AddDays(-11);
        var order = CreateTestOrder(judgeId, participantId, reassignmentDate);
        var judge = CreateTestJudge(judgeId);

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockJudgeService
            .Setup(j => j.GetJudges(
                It.IsAny<List<string>>(),
                It.IsAny<List<string>>()))
            .ReturnsAsync([]);

        await _job.Execute();

        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Never);
        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(
                EmailTemplate.ORDER_REASSIGNMENT,
                It.IsAny<string>(),
                It.IsAny<object>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_ReassignOrder_SendsNoRAJFoundEmailToSupportWhenNoRAJFound()
    {
        var supportAccount = "support@example.com";
        SetupConfiguration("5", "10", supportAccount: supportAccount);

        var judgeId = 101;
        var participantId = 123.45;
        var order = CreateTestOrder(judgeId, participantId, BcTimeZone.Now.AddDays(-11));
        order.OrderRequest.Referral.PackageId = 98765;
        order.OrderRequest.Referral.SentToName = "Judge Judy";
        var judge = CreateTestJudge(judgeId);

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockJudgeService
            .Setup(j => j.GetJudges(It.IsAny<List<string>>(), It.IsAny<List<string>>()))
            .ReturnsAsync([]);

        object capturedEmailData = null;
        _mockEmailTemplateService
            .Setup(e => e.SendEmailTemplateAsync(
                EmailTemplate.ORDER_REASSIGNMENT_NO_RAJ_FOUND,
                supportAccount,
                It.IsAny<object>()))
            .Callback<string, string, object>((_, _, data) => capturedEmailData = data)
            .Returns(Task.CompletedTask);

        await _job.Execute();

        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(
                EmailTemplate.ORDER_REASSIGNMENT_NO_RAJ_FOUND,
                supportAccount,
                It.IsAny<object>()),
            Times.Once);

        Assert.NotNull(capturedEmailData);
        var dataType = capturedEmailData.GetType();
        Assert.Equal(order.OrderRequest.Referral.PackageId, dataType.GetProperty("PackageId")?.GetValue(capturedEmailData));
        Assert.Equal("Judge Judy", dataType.GetProperty("JudgeName")?.GetValue(capturedEmailData));
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task Execute_ReassignOrder_SendsNoRAJFoundEmailToSupportWhenJudgeHasNoHomeLocation()
    {
        var supportAccount = "support@example.com";
        SetupConfiguration("5", "10", supportAccount: supportAccount);

        var judgeId = 101;
        var order = CreateTestOrder(judgeId, 123.45, BcTimeZone.Now.AddDays(-11));
        var judge = CreateTestJudge(judgeId);
        judge.HomeLocationId = null;

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        await _job.Execute();

        _mockLocationService.Verify(l => l.GetLocationByLocationIdAsync(It.IsAny<string>()), Times.Never);
        _mockJudgeService.Verify(
            j => j.GetJudges(It.IsAny<List<string>>(), It.IsAny<List<string>>()),
            Times.Never);
        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(
                EmailTemplate.ORDER_REASSIGNMENT_NO_RAJ_FOUND,
                supportAccount,
                It.IsAny<object>()),
            Times.Once);
        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Never);
    }

    [Fact]
    public async Task Execute_ReassignOrder_DoesNotSendNoRAJFoundEmailWhenRAJFound()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var rajId = 201;
        var order = CreateTestOrder(judgeId, 123.45, BcTimeZone.Now.AddDays(-11));
        var judge = CreateTestJudge(judgeId);
        var raj = CreateTestRAJ(rajId, 123.46);

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockJudgeService
            .Setup(j => j.GetJudges(It.IsAny<List<string>>(), It.IsAny<List<string>>()))
            .ReturnsAsync([raj]);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(rajId))
            .ReturnsAsync(CreateTestUser(rajId, "raj@example.com"));

        await _job.Execute();

        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(
                EmailTemplate.ORDER_REASSIGNMENT_NO_RAJ_FOUND,
                It.IsAny<string>(),
                It.IsAny<object>()),
            Times.Never);
    }

    [Fact]
    public async Task Execute_ReassignOrder_UpdatesOrderWithRAJDetails()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var rajId = 201;
        var rajPartId = 123.46;
        var reassignmentDate = BcTimeZone.Now.AddDays(-11);
        var participantId = 123.45;
        var order = CreateTestOrder(judgeId, participantId, reassignmentDate);
        var judge = CreateTestJudge(judgeId);
        var raj = CreateTestRAJ(rajId, rajPartId);
        var rajUser = CreateTestUser(rajId, "raj@example.com");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockJudgeService
            .Setup(j => j.GetJudges(
                It.Is<List<string>>(l => l.Contains("RAJ")),
                It.Is<List<string>>(l => l.Contains(judge.HomeLocationId.ToString()))))
            .ReturnsAsync([raj]);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(rajId))
            .ReturnsAsync(rajUser);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockEmailTemplateService
            .Setup(e => e.SendEmailTemplateAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>()))
            .Returns(Task.CompletedTask);

        var originalName = order.OrderRequest.Referral.SentToName;
        var originalPartId = order.OrderRequest.Referral.SentToPartId;

        await _job.Execute();

        var expectedRajName = $"{raj.FirstName} {raj.LastName}".Trim();
        _mockOrderRepo.Verify(
            r => r.UpdateAsync(It.Is<Order>(o =>
                o.OriginalSentToName == originalName &&
                o.OriginalSentToPartId == originalPartId &&
                o.OrderRequest.Referral.SentToPartId == rajPartId &&
                o.OrderRequest.Referral.SentToName == expectedRajName)),
            Times.AtLeastOnce
        );
    }

    [Fact]
    public async Task Execute_ReassignOrder_SendsEmailToRAJ()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var rajId = 201;
        var rajPartId = 123.46;
        var reassignmentDate = BcTimeZone.Now.AddDays(-11);
        var participantId = 123.45;
        var order = CreateTestOrder(judgeId, participantId, reassignmentDate);
        var judge = CreateTestJudge(judgeId);
        var raj = CreateTestRAJ(rajId, rajPartId);
        var rajUser = CreateTestUser(rajId, "raj@example.com");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockJudgeService
            .Setup(j => j.GetJudges(
                It.IsAny<List<string>>(),
                It.IsAny<List<string>>()))
            .ReturnsAsync([raj]);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(rajId))
            .ReturnsAsync(rajUser);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockEmailTemplateService
            .Setup(e => e.SendEmailTemplateAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>()))
            .Returns(Task.CompletedTask);

        await _job.Execute();

        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(
                EmailTemplate.ORDER_REASSIGNMENT,
                rajUser.Email,
                It.Is<object>(obj =>
                    obj.GetType().GetProperty("JudgeName") != null &&
                    obj.GetType().GetProperty("CaseFileNumber") != null &&
                    obj.GetType().GetProperty("LocationName") != null &&
                    obj.GetType().GetProperty("DateReceived") != null &&
                    obj.GetType().GetProperty("SupportAccount") != null &&
                    obj.GetType().GetProperty("IsPriority") != null &&
                    obj.GetType().GetProperty("PriorityTypeDesc") != null
                )),
            Times.Once
        );
    }

    [Fact]
    public async Task Execute_ReassignOrder_SkipsEmailWhenRAJUserNotFound()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var rajId = 201;
        var rajPartId = 123.46;
        var reassignmentDate = BcTimeZone.Now.AddDays(-11);
        var participantId = 123.45;
        var order = CreateTestOrder(judgeId, participantId, reassignmentDate);
        var judge = CreateTestJudge(judgeId);
        var raj = CreateTestRAJ(rajId, rajPartId);

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockJudgeService
            .Setup(j => j.GetJudges(
                It.IsAny<List<string>>(),
                It.IsAny<List<string>>()))
            .ReturnsAsync([raj]);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(rajId))
            .ReturnsAsync((UserDto)null);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        await _job.Execute();

        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Once);
        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_ReassignOrder_SkipsEmailWhenRAJUserHasNoEmail()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var rajId = 201;
        var rajPartId = 123.46;
        var reassignmentDate = BcTimeZone.Now.AddDays(-11);
        var participantId = 123.45;
        var order = CreateTestOrder(judgeId, participantId, reassignmentDate);
        var judge = CreateTestJudge(judgeId);
        var raj = CreateTestRAJ(rajId, rajPartId);
        var rajUser = CreateTestUser(rajId, ""); // Empty email

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockJudgeService
            .Setup(j => j.GetJudges(
                It.IsAny<List<string>>(),
                It.IsAny<List<string>>()))
            .ReturnsAsync([raj]);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(rajId))
            .ReturnsAsync(rajUser);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        await _job.Execute();

        _mockOrderRepo.Verify(r => r.UpdateAsync(It.IsAny<Order>()), Times.Once);
        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_SendReminder_SkipsWhenMaxRemindersReached()
    {
        SetupConfiguration("5", "10", "2", "1");

        var judgeId = 101;
        var reminderDate = BcTimeZone.Now.AddDays(-6);
        var participantId = 123.45;
        var order = CreateTestOrder(judgeId, participantId, reminderDate);
        order.ReminderNotificationsSent = 2; // Already at max

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        await _job.Execute();

        _mockJudgeService.Verify(j => j.GetJudge(It.IsAny<int>()), Times.Never);
        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Execute_ReassignOrder_SkipsWhenMaxReassignmentsReached()
    {
        SetupConfiguration("5", "10", "1", "2");

        var judgeId = 101;
        var reassignmentDate = BcTimeZone.Now.AddDays(-11);
        var participantId = 123.45;
        var order = CreateTestOrder(judgeId, participantId, reassignmentDate);
        order.ReassignmentNotificationsSent = 2; // Already at max

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        await _job.Execute();

        _mockJudgeService.Verify(j => j.GetJudge(It.IsAny<int>()), Times.Never);
        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>()),
            Times.Never
        );
    }

    #endregion

    #region GetRAJForJudge Tests

    [Fact]
    public async Task Execute_GetRAJForJudge_CallsJudgeServiceWithCorrectParameters()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var reassignmentDate = BcTimeZone.Now.AddDays(-11);
        var participantId = 123.45;
        var order = CreateTestOrder(judgeId, participantId, reassignmentDate);
        var judge = CreateTestJudge(judgeId);
        judge.HomeLocationId = 456;
        SetupLocations("456", "2");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockJudgeService
            .Setup(j => j.GetJudges(
                It.IsAny<List<string>>(),
                It.IsAny<List<string>>()))
            .ReturnsAsync([]);

        await _job.Execute();

        _mockJudgeService.Verify(
            j => j.GetJudges(
                It.Is<List<string>>(l => l.Contains("RAJ")),
                It.Is<List<string>>(l => l.Contains("456"))),
            Times.Once
        );
        _mockLocationService.Verify(l => l.GetLocationByLocationIdAsync("456"), Times.Once);
        _mockLocationService.Verify(l => l.GetLocationsByRegionCodeAsync("2"), Times.Once);
    }

    [Fact]
    public async Task Execute_GetRAJForJudge_ReturnsFirstRAJ_WhenMultipleFound()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var raj1Id = 201;
        var raj1PartId = 123.45;
        var raj2Id = 202;
        var raj2PartId = 123.46;
        var reassignmentDate = BcTimeZone.Now.AddDays(-11);
        var participantId = 123.47;
        var order = CreateTestOrder(judgeId, participantId, reassignmentDate);
        var judge = CreateTestJudge(judgeId);
        var raj1 = CreateTestRAJ(raj1Id, raj1PartId);
        var raj2 = CreateTestRAJ(raj2Id, raj2PartId);
        var rajUser = CreateTestUser(raj1Id, "raj1@example.com");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockJudgeService
            .Setup(j => j.GetJudges(
                It.IsAny<List<string>>(),
                It.IsAny<List<string>>()))
            .ReturnsAsync([raj1, raj2]);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(raj1Id))
            .ReturnsAsync(rajUser);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockEmailTemplateService
            .Setup(e => e.SendEmailTemplateAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>()))
            .Returns(Task.CompletedTask);

        await _job.Execute();

        _mockOrderRepo.Verify(
            r => r.UpdateAsync(It.Is<Order>(o => o.OrderRequest.Referral.SentToPartId == raj1PartId)),
            Times.AtLeastOnce
        );
    }

    #endregion

    #region Helper Method Tests

    [Fact]
    public async Task Execute_GetJudgeName_HandlesJudgeWithoutNames()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var participantId = 123.45;
        var reminderDate = BcTimeZone.Now.AddDays(-6);
        var order = CreateTestOrder(judgeId, participantId, reminderDate);
        var judge = CreateTestJudge(judgeId);
        judge.Names = null; // No names
        var user = CreateTestUser(judgeId, "judge@example.com");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(judgeId))
            .ReturnsAsync(user);

        object capturedEmailData = null;
        _mockEmailTemplateService
            .Setup(e => e.SendEmailTemplateAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>()))
            .Callback<string, string, object>((template, email, data) => capturedEmailData = data)
            .Returns(Task.CompletedTask);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        await _job.Execute();

        var judgeNameProp = capturedEmailData?.GetType().GetProperty("JudgeName");
        Assert.NotNull(capturedEmailData);
        Assert.Equal("Judge", judgeNameProp?.GetValue(capturedEmailData));
    }

    [Fact]
    public async Task Execute_GetRajName_FormatsNameCorrectly()
    {
        SetupConfiguration("5", "10");

        var judgeId = 101;
        var participantId = 123.45;
        var rajId = 201;
        var rajPartId = 123.46;
        var reassignmentDate = BcTimeZone.Now.AddDays(-11);
        var order = CreateTestOrder(judgeId, participantId, reassignmentDate);
        var judge = CreateTestJudge(judgeId);
        var raj = CreateTestRAJ(rajId, rajPartId);
        raj.FirstName = "John";
        raj.LastName = "Doe";
        var rajUser = CreateTestUser(rajId, "raj@example.com");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order]);

        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId))
            .ReturnsAsync(judge);

        _mockJudgeService
            .Setup(j => j.GetJudges(
                It.IsAny<List<string>>(),
                It.IsAny<List<string>>()))
            .ReturnsAsync([raj]);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(rajId))
            .ReturnsAsync(rajUser);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockEmailTemplateService
            .Setup(e => e.SendEmailTemplateAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>()))
            .Returns(Task.CompletedTask);

        await _job.Execute();

        _mockOrderRepo.Verify(
            r => r.UpdateAsync(It.Is<Order>(o => o.OrderRequest.Referral.SentToName == "John Doe")),
            Times.AtLeastOnce
        );
    }

    #endregion

    #region Error Handling Tests

    [Fact]
    public async Task Execute_SendReminder_ContinuesOnException()
    {
        SetupConfiguration("5", "10");

        var judgeId1 = 101;
        var judgeId2 = 102;
        var reminderDate = BcTimeZone.Now.AddDays(-6);
        var participantId1 = 123.45;
        var participantId2 = 124.45;
        var order1 = CreateTestOrder(judgeId1, participantId1, reminderDate);
        var order2 = CreateTestOrder(judgeId2, participantId2, reminderDate);
        var judge2 = CreateTestJudge(judgeId2);
        var user2 = CreateTestUser(judgeId2, "judge2@example.com");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order1, order2]);

        // First judge throws exception
        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId1))
            .ThrowsAsync(new Exception("Test exception"));

        // Second judge succeeds
        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId2))
            .ReturnsAsync(judge2);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(judgeId2))
            .ReturnsAsync(user2);

        _mockEmailTemplateService
            .Setup(e => e.SendEmailTemplateAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>()))
            .Returns(Task.CompletedTask);

        await _job.Execute();

        _mockEmailTemplateService.Verify(
            e => e.SendEmailTemplateAsync(
                "Order Reminder",
                "judge2@example.com",
                It.IsAny<object>()),
            Times.Once
        );
    }

    [Fact]
    public async Task Execute_ReassignOrder_ContinuesOnException()
    {
        SetupConfiguration("5", "10");

        var judgeId1 = 101;
        var judgeId2 = 102;
        var rajId = 201;
        var rajPartId = 123.46;
        var reassignmentDate = BcTimeZone.Now.AddDays(-11);
        var participantId1 = 123.45;
        var participantId2 = 124.45;
        var order1 = CreateTestOrder(judgeId1, participantId1, reassignmentDate);
        var order2 = CreateTestOrder(judgeId2, participantId2, reassignmentDate);
        var judge2 = CreateTestJudge(judgeId2);
        var raj = CreateTestRAJ(rajId, rajPartId);
        var rajUser = CreateTestUser(rajId, "raj@example.com");

        _mockOrderRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Order, bool>>>()))
            .ReturnsAsync([order1, order2]);

        // First judge throws exception
        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId1))
            .ThrowsAsync(new Exception("Test exception"));

        // Second judge succeeds
        _mockJudgeService
            .Setup(j => j.GetJudge(judgeId2))
            .ReturnsAsync(judge2);

        _mockJudgeService
            .Setup(j => j.GetJudges(
                It.IsAny<List<string>>(),
                It.IsAny<List<string>>()))
            .ReturnsAsync([raj]);

        _mockUserService
            .Setup(u => u.GetByJudgeIdAsync(rajId))
            .ReturnsAsync(rajUser);

        _mockOrderRepo
            .Setup(r => r.UpdateAsync(It.IsAny<Order>()))
            .Returns(Task.CompletedTask);

        _mockEmailTemplateService
            .Setup(e => e.SendEmailTemplateAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<object>()))
            .Returns(Task.CompletedTask);

        await _job.Execute();

        _mockOrderRepo.Verify(
            r => r.UpdateAsync(It.Is<Order>(o => o.Id == order2.Id)),
            Times.AtLeastOnce
        );
    }

    #endregion
}
