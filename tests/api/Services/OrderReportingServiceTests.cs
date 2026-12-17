#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using CsvHelper;
using Mapster;
using MapsterMapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using PCSSCommon.Models;
using Scv.Api.Infrastructure.Mappings;
using Scv.Api.Models;
using Scv.Api.Services;
using Scv.Core.Helpers;
using Scv.Db.Repositories;
using Scv.Models.Order;
using Xunit;

namespace tests.api.Services;

public sealed class OrderReportingServiceTests
{
    private const string OrderId = "abcdef0123456789abcdef01";
    private readonly Mock<IOrderQueryRepository> _repository = new();
    private readonly Mock<IJudgeService> _judges = new();
    private readonly Mock<ILogger<OrderReportingService>> _logger = new();
    private readonly IConfiguration _configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
    private readonly OrderReportingService _service;

    public OrderReportingServiceTests()
    {
        var config = new TypeAdapterConfig();
        OrderMapping.Register(config);
        _service = new OrderReportingService(_repository.Object, _judges.Object, new Mapper(config), _logger.Object,
            _configuration);
        _judges.Setup(judges => judges.GetJudges(null, null)).ReturnsAsync(Array.Empty<PersonSearchItem>());
        SetupSearch().ReturnsAsync(new OrderSearchPage([], 0));
    }

    [Fact]
    public async Task DetailsMapAllFieldsAndUseThePcssNameForTheAssignedJudge()
    {
        var received = new DateTimeOffset(2026, 12, 16, 7, 0, 0, TimeSpan.Zero);
        var updated = received.AddMinutes(10);
        var processed = updated.AddMinutes(15);
        var record = Row(52, "Stored name") with
        {
            PackageNumber = 0,
            OrderTypeCode = "PFM",
            PriorityCode = "OTHR",
            Status = (OrderStatus)99,
            SubmitStatus = SubmitStatus.Pending,
            Signed = false,
            ReceivedUtc = received.DateTime,
            UpdatedUtc = DateTime.SpecifyKind(updated.DateTime, DateTimeKind.Local),
            ProcessedUtc = processed.UtcDateTime,
            FileNumber = "REG-001",
            StyleOfCause = "Smith v. Jones",
            Location = "Victoria"
        };
        _repository.Setup(repository => repository.GetByIdAsync(OrderId, CancellationToken.None)).ReturnsAsync(record);
        _judges.Setup(judges => judges.GetJudges(null, null)).ReturnsAsync(
            [new PersonSearchItem { PersonId = 52, FullName = "Current judge" }]);

        var details = await _service.GetOrderDetailsAsync(OrderId.ToUpperInvariant(), CancellationToken.None);

        Assert.NotNull(details);
        Assert.Equal(new OrderAdminDetailsResponse(
            OrderId: OrderId,
            PackageNumber: 0,
            JudgeId: 52,
            JudgeName: "Current judge",
            OrderTypeCode: "PFM",
            PriorityCode: "OTHR",
            Status: (OrderStatus)99,
            SubmitStatus: SubmitStatus.Pending,
            Signed: false,
            ReceivedUtc: received,
            UpdatedUtc: updated,
            ProcessedUtc: processed,
            FileNumber: "REG-001",
            StyleOfCause: "Smith v. Jones",
            Location: "Victoria"), details);
        Assert.Equal(TimeSpan.Zero, details.ReceivedUtc?.Offset);
        Assert.Equal(TimeSpan.Zero, details.UpdatedUtc?.Offset);
        Assert.Equal(TimeSpan.Zero, details.ProcessedUtc?.Offset);
        _repository.Verify(repository => repository.GetByIdAsync(OrderId, CancellationToken.None), Times.Once);
        _repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DetailsPreservesNullableFieldsAndUsesThePersistedNameWhenPcssFails()
    {
        _repository.Setup(repository => repository.GetByIdAsync(OrderId, CancellationToken.None))
            .ReturnsAsync(Row(52, "Stored name"));
        _judges.Setup(judges => judges.GetJudges(null, null)).ThrowsAsync(new TimeoutException());

        var details = await _service.GetOrderDetailsAsync(OrderId, CancellationToken.None);

        Assert.Equal(new OrderAdminDetailsResponse(
            OrderId: OrderId,
            PackageNumber: null,
            JudgeId: 52,
            JudgeName: "Stored name",
            OrderTypeCode: null,
            PriorityCode: null,
            Status: null,
            SubmitStatus: null,
            Signed: null,
            ReceivedUtc: null,
            UpdatedUtc: null,
            ProcessedUtc: null,
            FileNumber: null,
            StyleOfCause: null,
            Location: null), details);
    }

    [Theory]
    [InlineData("10", 0)]
    [InlineData(null, null)]
    public async Task DetailsRemainsAvailableWhenTheJudgeListingFails(string? threshold, int? expected)
    {
        _configuration["ORDER_REASSIGNMENT_THRESHOLD_DAYS"] = threshold;
        _configuration["ORDER_MAX_REASSIGNMENT_NOTIFICATIONS"] = "1";
        _repository.Setup(repository => repository.GetByIdAsync(OrderId, CancellationToken.None))
            .ReturnsAsync(Row(52, "Stored name") with
            {
                Status = OrderStatus.Pending,
                SubmitStatus = SubmitStatus.Pending,
                ReceivedUtc = new DateTime(2000, 1, 1, 2, 0, 0, DateTimeKind.Utc)
            });
        _judges.Setup(judges => judges.GetJudges(null, null)).ThrowsAsync(new TimeoutException());

        var details = await _service.GetOrderDetailsAsync(OrderId, CancellationToken.None);

        Assert.NotNull(details);
        Assert.Equal(expected, details.AutomaticReassignmentDaysRemaining);
        Assert.Equal("Stored name", details.JudgeName);
        _repository.Verify(repository => repository.GetByIdAsync(OrderId, CancellationToken.None), Times.Once);
        _repository.VerifyNoOtherCalls();
        _judges.Verify(judges => judges.GetJudges(null, null), Times.Once);
        _judges.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(0, "10", "1", 0, null, 10)]
    [InlineData(0, "10", "1", 1, null, null)]
    [InlineData(5, "10", "1", 0, "OTHR", 5)]
    [InlineData(8, "10", "1", 0, "CRTD", 2)]
    [InlineData(9, "10", "1", 0, null, 1)]
    [InlineData(10, "10", "1", 0, null, 0)]
    [InlineData(11, "10", "1", 0, null, 0)]
    [InlineData(4, "7", "3", 2, null, 3)]
    [InlineData(4, "7", "3", 3, null, null)]
    [InlineData(4, "7", "3", 4, null, null)]
    public void AutomaticReassignmentUsesStoredCalendarDateAndConfiguredLimits(int ageInDays, string threshold,
        string maximum, int notificationsSent, string? priority, int? expected)
    {
        _configuration["ORDER_REASSIGNMENT_THRESHOLD_DAYS"] = threshold;
        _configuration["ORDER_MAX_REASSIGNMENT_NOTIFICATIONS"] = maximum;
        var today = new DateTime(2026, 12, 16);
        var record = Row(52, "Stored name") with
        {
            Status = OrderStatus.Pending,
            SubmitStatus = SubmitStatus.Pending,
            ReceivedUtc = DateTime.SpecifyKind(today.AddDays(-ageInDays).AddHours(2), DateTimeKind.Utc),
            PriorityCode = priority,
            ReassignmentNotificationsSent = notificationsSent
        };

        Assert.Equal(expected, _service.GetAutomaticReassignmentDaysRemaining(record, today));
    }

    [Theory]
    [InlineData(null, "1", 0, null)]
    [InlineData("", "1", 0, null)]
    [InlineData("10", null, 0, null)]
    [InlineData("10", "", 0, null)]
    [InlineData(null, null, 0, null)]
    [InlineData("invalid", "1", 0, 10)]
    [InlineData("10", "invalid", 0, 10)]
    [InlineData("10", "invalid", 1, null)]
    [InlineData("invalid", "invalid", 0, 10)]
    [InlineData(" ", "\t", 0, 10)]
    public void AutomaticReassignmentRequiresNonEmptySettingsAndUsesFallbacksForNonNumericValues(
        string? threshold, string? maximum, int notificationsSent, int? expected)
    {
        _configuration["ORDER_REASSIGNMENT_THRESHOLD_DAYS"] = threshold;
        _configuration["ORDER_MAX_REASSIGNMENT_NOTIFICATIONS"] = maximum;
        var today = new DateTime(2026, 12, 16);
        var record = Row(52, "Stored name") with
        {
            Status = OrderStatus.Pending,
            SubmitStatus = SubmitStatus.Pending,
            ReceivedUtc = today,
            ReassignmentNotificationsSent = notificationsSent
        };

        Assert.Equal(expected, _service.GetAutomaticReassignmentDaysRemaining(record, today));
    }

    [Theory]
    [InlineData(OrderStatus.OrderMade, SubmitStatus.Pending, true)]
    [InlineData(OrderStatus.Pending, SubmitStatus.Sending, true)]
    [InlineData(OrderStatus.Pending, null, true)]
    [InlineData(OrderStatus.Pending, SubmitStatus.Pending, false)]
    public void AutomaticReassignmentRequiresPendingStatusesAndAKnownReceivedDate(
        OrderStatus status, SubmitStatus? submitStatus, bool hasReceivedDate)
    {
        _configuration["ORDER_REASSIGNMENT_THRESHOLD_DAYS"] = "10";
        _configuration["ORDER_MAX_REASSIGNMENT_NOTIFICATIONS"] = "1";
        var today = new DateTime(2026, 12, 16);
        var record = Row(52, "Stored name") with
        {
            Status = status,
            SubmitStatus = submitStatus,
            ReceivedUtc = hasReceivedDate ? today : null
        };

        Assert.Null(_service.GetAutomaticReassignmentDaysRemaining(record, today));
    }

    [Fact]
    public async Task DetailsCanCancelWhileWaitingForTheJudgeListing()
    {
        using var cancellation = new CancellationTokenSource();
        var judges = new TaskCompletionSource<IEnumerable<PersonSearchItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _repository.Setup(repository => repository.GetByIdAsync(OrderId, cancellation.Token))
            .ReturnsAsync(Row(52, "Stored name"));
        _judges.Setup(service => service.GetJudges(null, null)).Returns(judges.Task);

        var request = _service.GetOrderDetailsAsync(OrderId, cancellation.Token);
        cancellation.Cancel();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        judges.SetResult([]);
        _judges.Verify(service => service.GetJudges(null, null), Times.Once);
    }

    [Fact]
    public async Task SearchUsesUnfilteredCriteriaAndRepositoryDefaultOrdering()
    {
        using var cancellation = new CancellationTokenSource();
        var response = await _service.SearchAsync(new(), cancellation.Token);

        Assert.Empty(response.Records);
        Assert.Equal(0, response.TotalCount);
        _repository.Verify(repository => repository.SearchAsync(new OrderSearchCriteria(), 0, 50,
            OrderSearchSortField.Received, true, cancellation.Token), Times.Once);
        _judges.Verify(judges => judges.GetJudges(null, null), Times.Once);
    }

    [Fact]
    public async Task SearchNormalizesCombinedCriteriaAndKeepsExplicitFalseAndZeroStatuses()
    {
        await _service.SearchAsync(new OrderSearchRequest
        {
            OrderId = OrderId.ToUpperInvariant(),
            PackageNumber = 42,
            JudgeId = 0,
            OrderTypeCode = "pfm",
            PriorityCode = OrderSearchRequest.NoPriority,
            Status = OrderStatus.Unapproved,
            SubmitStatus = SubmitStatus.Pending,
            Signed = false,
            Page = 3,
            PageSize = 20,
            SortField = OrderSearchSortField.SubmitStatus,
            Descending = false
        }, CancellationToken.None);

        var expected = new OrderSearchCriteria
        {
            OrderId = OrderId,
            PackageNumber = 42,
            JudgeId = 0,
            OrderTypeCode = "PFM",
            PriorityCode = "",
            Status = OrderStatus.Unapproved,
            SubmitStatus = SubmitStatus.Pending,
            Signed = false
        };
        _repository.Verify(repository => repository.SearchAsync(expected, 40, 20, OrderSearchSortField.SubmitStatus,
            false, CancellationToken.None), Times.Once);
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData("2026-01-12", null, "2026-01-12T07:00:00Z", "2026-01-13T07:00:00Z")]
    [InlineData(null, "2026-07-12", null, "2026-07-13T07:00:00Z")]
    [InlineData("2026-07-12", "2026-07-12", "2026-07-12T07:00:00Z", "2026-07-13T07:00:00Z")]
    [InlineData("2026-07-12", "2026-07-15", "2026-07-12T07:00:00Z", "2026-07-16T07:00:00Z")]
    [InlineData("0001-01-01", null, "0001-01-01T07:00:00Z", "0001-01-02T07:00:00Z")]
    [InlineData("9999-12-30", null, "9999-12-30T07:00:00Z", "9999-12-31T07:00:00Z")]
    public async Task SearchPassesExactInclusiveAndExclusiveUtcBoundaries(
        string? from, string? to, string? expectedFrom, string? expectedUntil)
    {
        var lower = ParseUtc(expectedFrom);
        var upper = ParseUtc(expectedUntil);
        var criteria = new OrderSearchCriteria { ReceivedFromUtc = lower, ReceivedToUtcExclusive = upper };

        await _service.SearchAsync(new OrderSearchRequest { ReceivedFrom = ParseDate(from), ReceivedTo = ParseDate(to) },
            CancellationToken.None);

        _repository.Verify(repository => repository.SearchAsync(
            It.Is<OrderSearchCriteria>(actual => actual == criteria
                && (lower == null || actual.ReceivedFromUtc.GetValueOrDefault().Kind == DateTimeKind.Utc)
                && (upper == null || actual.ReceivedToUtcExclusive.GetValueOrDefault().Kind == DateTimeKind.Utc)),
            0, 50, OrderSearchSortField.Received, true, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task SearchPreservesTheInstantAtTheLowerBoundaryAndNullableMetadata()
    {
        var exactLower = new DateTime(2026, 1, 12, 7, 0, 0, DateTimeKind.Utc);
        var lowerRecord = Row(1, "Persisted") with
        {
            PackageNumber = 42,
            OrderTypeCode = "PSC",
            PriorityCode = "PRO",
            Status = OrderStatus.AwaitingDocumentation,
            SubmitStatus = SubmitStatus.Sending,
            Signed = false,
            ReceivedUtc = exactLower
        };
        SetupSearch().ReturnsAsync(new OrderSearchPage([lowerRecord, Row(null, null)], 75));

        var result = await _service.SearchAsync(new(), CancellationToken.None);

        Assert.Equal(75, result.TotalCount);
        Assert.Equal(new OrderSearchRow(OrderId, 42, 1, "Persisted", "PSC", "PRO", OrderStatus.AwaitingDocumentation,
            SubmitStatus.Sending, false, new DateTimeOffset(exactLower)), result.Records[0]);
        var timestamp = Assert.IsType<DateTimeOffset>(result.Records[0].ReceivedUtc);
        Assert.Equal(TimeSpan.Zero, timestamp.Offset);
        Assert.Equal(new DateTime(2026, 1, 12), timestamp.ToOffset(BcTimeZone.Instance.BaseUtcOffset).DateTime);
        Assert.Equal(new OrderSearchRow(OrderId, null, null, "", null, null, null, null, null, null), result.Records[1]);
    }

    [Fact]
    public async Task SearchPassesTheExclusiveDayBoundaryAndReturnsTheRepositoryPageUnchangedInOrder()
    {
        var lower = new DateTime(2026, 7, 2, 7, 0, 0, DateTimeKind.Utc);
        var exclusiveUpper = lower.AddDays(1);
        var lastMatchingInstant = exclusiveUpper.AddMilliseconds(-1);
        var criteria = new OrderSearchCriteria { ReceivedFromUtc = lower, ReceivedToUtcExclusive = exclusiveUpper };
        _repository.Setup(repository => repository.SearchAsync(criteria, 0, 50, OrderSearchSortField.Received, true,
            CancellationToken.None)).ReturnsAsync(new OrderSearchPage(
            [Row(7, "Last matching") with { ReceivedUtc = lastMatchingInstant }, Row(8, "Inclusive start") with { ReceivedUtc = lower }], 2));

        var response = await _service.SearchAsync(new OrderSearchRequest { ReceivedFrom = new DateOnly(2026, 7, 2) },
            CancellationToken.None);

        Assert.Equal(new DateTimeOffset?[] { lastMatchingInstant, lower }, response.Records.Select(row => row.ReceivedUtc));
        _repository.Verify(repository => repository.SearchAsync(criteria, 0, 50, OrderSearchSortField.Received, true,
            CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task SearchResolvesPersonIdsAndKeepsPerOrderFallbacksAndMissingIds()
    {
        SetupSearch().ReturnsAsync(new OrderSearchPage(
            [Row(7, "Original"), Row(8, "Order one"), Row(8, "Order two"), Row(9, "Historic"),
                Row(null, "Unassigned fallback"), Row(null, null), Row(10, "  ")], 7));
        _judges.Setup(judges => judges.GetJudges(null, null)).ReturnsAsync(new[]
        {
            new PersonSearchItem { PersonId = 100, ParticipantId = 7, FullName = "Wrong identity" },
            new PersonSearchItem { PersonId = 7, ParticipantId = 300, FullName = " " },
            new PersonSearchItem { PersonId = 7, ParticipantId = 301, FullName = "Current name" },
            new PersonSearchItem { PersonId = 7, ParticipantId = 302, FullName = "Duplicate" },
            new PersonSearchItem { PersonId = 8, FullName = "\t" }
        });

        var rows = (await _service.SearchAsync(new(), CancellationToken.None)).Records;

        Assert.Equal(new int?[] { 7, 8, 8, 9, null, null, 10 }, rows.Select(row => row.JudgeId));
        Assert.Equal(new[] { "Current name", "Order one", "Order two", "Historic", "Unassigned fallback", "", "" },
            rows.Select(row => row.JudgeName));
        _judges.Verify(judges => judges.GetJudges(null, null), Times.Once);
        _judges.Verify(judges => judges.GetJudge(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task FilterOptionsUsePersistedIdentitiesAndTheirLatestFallbackNames()
    {
        using var cancellation = new CancellationTokenSource();
        _repository.Setup(repository => repository.GetAssignedJudgeOptionsAsync(cancellation.Token))
            .ReturnsAsync(new AssignedJudgeOption[] { new(0, "Latest zero"), new(7, "Older name"), new(8, null) });
        _judges.Setup(judges => judges.GetJudges(null, null)).ReturnsAsync(new[]
        {
            new PersonSearchItem { PersonId = 7, FullName = "Current judge" },
            new PersonSearchItem { PersonId = 9, FullName = "PCSS only" }
        });

        var result = await _service.GetSearchJudgesAsync(cancellation.Token);

        Assert.Equal(new OrderSearchJudgeOption[] { new(0, "Latest zero"), new(7, "Current judge"), new(8, "") },
            result.AssignedJudges);
        _repository.Verify(repository => repository.GetAssignedJudgeOptionsAsync(cancellation.Token), Times.Once);
        _repository.VerifyNoOtherCalls();
        _judges.Verify(judges => judges.GetJudges(null, null), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReportingStartsJudgeLookupThenQueriesTheRepositoryWhileLookupIsPending(bool filters)
    {
        var listing = new TaskCompletionSource<IEnumerable<PersonSearchItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var database = new TaskCompletionSource<OrderSearchPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var filterDatabase = new TaskCompletionSource<IReadOnlyList<AssignedJudgeOption>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupStarted = false;
        _judges.Setup(judges => judges.GetJudges(null, null)).Callback(() => lookupStarted = true).Returns(listing.Task);
        SetupSearch().Callback(() => Assert.True(lookupStarted)).Returns(database.Task);
        _repository.Setup(repository => repository.GetAssignedJudgeOptionsAsync(CancellationToken.None))
            .Callback(() => Assert.True(lookupStarted)).Returns(filterDatabase.Task);

        var reporting = RunReportAsync(filters);

        if (filters)
        {
            _repository.Verify(repository => repository.GetAssignedJudgeOptionsAsync(CancellationToken.None), Times.Once);
            filterDatabase.SetResult([new AssignedJudgeOption(7, "Original")]);
        }
        else
        {
            _repository.Verify(repository => repository.SearchAsync(new OrderSearchCriteria(), 0, 50,
                OrderSearchSortField.Received, true, CancellationToken.None), Times.Once);
            database.SetResult(new OrderSearchPage([Row(7, "Original")], 1));
        }

        Assert.False(reporting.IsCompleted);
        listing.SetResult([new PersonSearchItem { PersonId = 7, FullName = "Current" }]);
        Assert.Equal("Current", Assert.Single(await reporting));
        _judges.Verify(judges => judges.GetJudges(null, null), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchFallsBackOnListingOrEnumerationFailure(bool deferred)
    {
        SetupSearch().ReturnsAsync(new OrderSearchPage([Row(7, "Stored")], 1));
        var lookup = _judges.Setup(judges => judges.GetJudges(null, null));
        if (deferred)
        {
            lookup.ReturnsAsync(BrokenListing());
        }
        else
        {
            lookup.ThrowsAsync(new TimeoutException("PCSS response body"));
        }

        var response = await _service.SearchAsync(new(), CancellationToken.None);

        Assert.Equal("Stored", Assert.Single(response.Records).JudgeName);
        _logger.Verify(logger => logger.Log(LogLevel.Warning, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("TimeoutException")
                && !state.ToString()!.Contains("PCSS response body")), null,
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public async Task FilterOptionsFallBackWhenPcssTimesOutWithoutRequestCancellation()
    {
        _repository.Setup(repository => repository.GetAssignedJudgeOptionsAsync(CancellationToken.None))
            .ReturnsAsync(new AssignedJudgeOption[] { new(7, "Historic") });
        _judges.Setup(judges => judges.GetJudges(null, null)).ThrowsAsync(new TaskCanceledException());

        Assert.Equal("Historic", Assert.Single(await RunReportAsync(filters: true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DatabaseFailureTakesPrecedenceOverLookupFailure(bool filters)
    {
        var error = new InvalidOperationException("Database failed");
        SetupSearch().ThrowsAsync(error);
        _repository.Setup(repository => repository.GetAssignedJudgeOptionsAsync(CancellationToken.None)).ThrowsAsync(error);
        _judges.Setup(judges => judges.GetJudges(null, null)).ThrowsAsync(new TimeoutException());

        Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() => RunReportAsync(filters)));
        _judges.Verify(judges => judges.GetJudges(null, null), Times.Once);
    }

    [Fact]
    public async Task DatabaseFailureReturnsBeforeTheJudgeListingAndObservesALateLookupFailure()
    {
        var listing = new TaskCompletionSource<IEnumerable<PersonSearchItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var logged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var databaseError = new InvalidOperationException("Database failed");
        _judges.Setup(judges => judges.GetJudges(null, null)).Returns(listing.Task);
        SetupSearch().ThrowsAsync(databaseError);
        _logger.Setup(logger => logger.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), null,
            It.IsAny<Func<It.IsAnyType, Exception?, string>>())).Callback(() => logged.SetResult());

        var report = _service.SearchAsync(new(), CancellationToken.None);

        Assert.True(report.IsCompleted);
        Assert.Same(databaseError, await Assert.ThrowsAsync<InvalidOperationException>(() => report));
        listing.SetException(new TimeoutException());
        await logged.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationEndsTheReportWhileJudgeLookupIsPending(bool filters)
    {
        using var cancellation = new CancellationTokenSource();
        var listing = new TaskCompletionSource<IEnumerable<PersonSearchItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _judges.Setup(judges => judges.GetJudges(null, null)).Returns(listing.Task);
        _repository.Setup(repository => repository.GetAssignedJudgeOptionsAsync(cancellation.Token))
            .ReturnsAsync(Array.Empty<AssignedJudgeOption>());

        var reporting = RunReportAsync(filters, cancellation.Token);
        Assert.False(reporting.IsCompleted);
        cancellation.Cancel();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reporting);
        Assert.Equal(cancellation.Token, error.CancellationToken);
        listing.SetResult([]);
    }

    [Fact]
    public async Task ExportWritesEveryRowInRepositoryOrderWithTheExactColumnsAndBcTimes()
    {
        var received = new DateTime(2019, 1, 16, 6, 30, 0, DateTimeKind.Utc);
        var style = "Émilie, \"Applicant\"\r\nand 李";
        var first = Row(7, "Persisted") with
        {
            OrderId = "abcdef0123456789abcdef09",
            PackageNumber = 0,
            OrderTypeCode = "PSC",
            PriorityCode = "OTHR",
            Status = OrderStatus.Unapproved,
            SubmitStatus = SubmitStatus.Pending,
            Signed = true,
            ReceivedUtc = received,
            UpdatedUtc = DateTime.SpecifyKind(received.AddHours(1), DateTimeKind.Unspecified),
            ProcessedUtc = DateTime.SpecifyKind(received.AddHours(2), DateTimeKind.Local),
            FileNumber = "123456-1",
            StyleOfCause = style,
            Location = "Victoria"
        };
        var second = Row(8, "Historical name") with
        {
            OrderId = "abcdef0123456789abcdef08",
            PackageNumber = 0,
            OrderTypeCode = "Legacy type",
            PriorityCode = "Legacy priority",
            Status = (OrderStatus)(-1),
            SubmitStatus = (SubmitStatus)42,
            Signed = false,
            ReceivedUtc = received
        };
        _repository.Setup(repository => repository.ExportAsync(new OrderSearchCriteria(), CancellationToken.None))
            .Returns(new[] { first, second, Row(null, null) }.ToAsyncEnumerable());
        _judges.Setup(judges => judges.GetJudges(null, null)).ReturnsAsync(new[]
        {
            new PersonSearchItem { PersonId = 7, FullName = "PCSS name" },
            new PersonSearchItem { PersonId = 8, FullName = " " }
        });

        using var stream = await _service.ExportAsync(new OrderSearchRequest
        {
            Page = 3,
            PageSize = 1,
            SortField = OrderSearchSortField.PackageNumber,
            Descending = false
        }, CancellationToken.None);

        Assert.Equal(0, stream.Position);
        var preamble = new byte[3];
        stream.ReadExactly(preamble);
        Assert.Equal(new byte[] { 0xef, 0xbb, 0xbf }, preamble);
        stream.Position = 0;
        using var csv = CsvReader.Create(stream, new CsvReaderOptions { Separator = ',' }, leaveOpen: true);
        Assert.Equal(new[]
        {
            "ID", "Package #", "Type", "Priority", "Status", "Submit Status", "Signed", "Received Date/Time",
            "Updated Date/Time", "Processed Date/Time", "Judge Assigned To", "File Number", "Style of Cause", "Location"
        }, csv.Headers.ToArray());
        var rows = ReadCsvRows(csv);
        Assert.Collection(rows,
            row => Assert.Equal(new[]
            {
                first.OrderId, "0", "Small Claims Order", "Other", "Unapproved", "Pending", "True", "2019-01-15 23:30:00 -07:00",
                "2019-01-16 00:30:00 -07:00", "2019-01-16 01:30:00 -07:00", "PCSS name", "123456-1", style, "Victoria"
            }, row),
            row => Assert.Equal(new[]
            {
                second.OrderId, "0", "Legacy type", "Legacy priority", "-1", "42", "False", "2019-01-15 23:30:00 -07:00",
                "", "", "Historical name", "", "", ""
            }, row),
            row => Assert.Equal(new[] { OrderId, "", "", "", "", "", "", "", "", "", "", "", "", "" }, row));
        _repository.Verify(repository => repository.ExportAsync(new OrderSearchCriteria(), CancellationToken.None), Times.Once);
        _repository.VerifyNoOtherCalls();
        _judges.Verify(judges => judges.GetJudges(null, null), Times.Once);
    }

    [Fact]
    public async Task ExportUsesTheAdministrativeNamesForAllDefinedStatuses()
    {
        OrderStatus[] statuses = Enum.GetValues<OrderStatus>();
        SubmitStatus[] submitStatuses = Enum.GetValues<SubmitStatus>();
        var records = statuses.Select((status, index) => Row(null, null) with
        {
            Status = status,
            SubmitStatus = submitStatuses[index % submitStatuses.Length]
        });
        _repository.Setup(repository => repository.ExportAsync(new OrderSearchCriteria(), CancellationToken.None))
            .Returns(records.ToAsyncEnumerable());

        using var stream = await _service.ExportAsync(new(), CancellationToken.None);
        using var csv = CsvReader.Create(stream, new CsvReaderOptions { Separator = ',' });

        var rows = ReadCsvRows(csv);
        Assert.Equal(new[] { "Unapproved", "Pending", "Approved", "Awaiting Documentation", "Order Made" }, rows.Select(row => row[4]));
        Assert.Equal(new[] { "Pending", "Sending", "Submitted", "Error", "Pending" }, rows.Select(row => row[5]));
    }

    [Theory]
    [InlineData("=1+1", true)]
    [InlineData("+1", true)]
    [InlineData("-1", true)]
    [InlineData("@SUM(1)", true)]
    [InlineData("\tordinary", true)]
    [InlineData("\rtest", true)]
    [InlineData("\ntest", true)]
    [InlineData("  =1+1", true)]
    [InlineData(" \v@SUM(1)", true)]
    [InlineData("\u00a0\u200b+1", true)]
    [InlineData("\ufeff-1", true)]
    [InlineData("＝1+1", true)]
    [InlineData("ordinary,\"=1+1\"\ntext", false)]
    [InlineData("  ordinary", false)]
    public async Task ExportProtectsUntrustedCsvTextWithoutChangingSafeFields(string value, bool escaped)
    {
        var record = Row(null, value) with
        {
            PackageNumber = -1,
            Signed = false,
            OrderTypeCode = value,
            PriorityCode = value,
            FileNumber = value,
            StyleOfCause = value,
            Location = value
        };
        _repository.Setup(repository => repository.ExportAsync(new OrderSearchCriteria(), CancellationToken.None))
            .Returns(new[] { record }.ToAsyncEnumerable());

        using var stream = await _service.ExportAsync(new(), CancellationToken.None);
        using var csv = CsvReader.Create(stream, new CsvReaderOptions { Separator = ',' });

        var expected = escaped ? "'" + value : value;
        Assert.Equal(new[] { OrderId, "-1", expected, expected, "", "", "False", "", "", "", expected, expected, expected, expected },
            Assert.Single(ReadCsvRows(csv)));
    }

    [Fact]
    public async Task ExportKeepsIndividualPersistedNamesWhenPcssFails()
    {
        _judges.Setup(judges => judges.GetJudges(null, null)).ThrowsAsync(new TimeoutException());
        _repository.Setup(repository => repository.ExportAsync(new OrderSearchCriteria(), CancellationToken.None))
            .Returns(new[] { Row(7, "First stored name"), Row(7, "Second stored name") }.ToAsyncEnumerable());

        using var stream = await _service.ExportAsync(new(), CancellationToken.None);
        using var csv = CsvReader.Create(stream, new CsvReaderOptions { Separator = ',' });

        Assert.Equal(new[] { "First stored name", "Second stored name" }, ReadCsvRows(csv).Select(row => row[10]));
        _judges.Verify(judges => judges.GetJudges(null, null), Times.Once);
        _repository.Verify(repository => repository.GetAssignedJudgeOptionsAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportReadsTheFirstRecordWhilePcssIsPendingAndDisposesTheEnumerator(bool cancelRequest)
    {
        using var cancellation = new CancellationTokenSource();
        var listing = new TaskCompletionSource<IEnumerable<PersonSearchItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupStarted = false;
        var reads = 0;
        var disposed = false;
        _judges.Setup(judges => judges.GetJudges(null, null)).Callback(() => lookupStarted = true).Returns(listing.Task);
        _repository.Setup(repository => repository.ExportAsync(new OrderSearchCriteria(), cancellation.Token)).Returns(ReadOrders());

        var export = _service.ExportAsync(new(), cancellation.Token);

        Assert.True(lookupStarted);
        Assert.Equal(1, reads);
        Assert.False(export.IsCompleted);
        if (cancelRequest)
        {
            cancellation.Cancel();
            var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export);
            Assert.Equal(cancellation.Token, exception.CancellationToken);
            Assert.Equal(1, reads);
        }

        listing.SetResult([new PersonSearchItem { PersonId = 7, FullName = "Current" }]);
        if (!cancelRequest)
        {
            using var stream = await export;
            using var csv = CsvReader.Create(stream, new CsvReaderOptions { Separator = ',' });
            Assert.Equal(new[] { "Current", "Unresolved judge" }, ReadCsvRows(csv).Select(row => row[10]));
            Assert.Equal(2, reads);
        }

        Assert.True(disposed);
        _judges.Verify(judges => judges.GetJudges(null, null), Times.Once);

        async IAsyncEnumerable<OrderSearchRecord> ReadOrders([EnumeratorCancellation] CancellationToken token = default)
        {
            try
            {
                await Task.CompletedTask;
                Assert.True(lookupStarted);
                Assert.Equal(cancellation.Token, token);
                reads++;
                yield return Row(7, "Original");
                reads++;
                yield return Row(8, "Unresolved judge");
            }
            finally
            {
                disposed = true;
            }
        }
    }

    [Fact]
    public async Task ExportCancellationDuringEnumerationDisposesTheEnumeratorWithoutReturningCsv()
    {
        using var cancellation = new CancellationTokenSource();
        var secondReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingRead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var orders = new Mock<IAsyncEnumerable<OrderSearchRecord>>();
        var enumerator = new Mock<IAsyncEnumerator<OrderSearchRecord>>();
        orders.Setup(records => records.GetAsyncEnumerator(cancellation.Token)).Returns(enumerator.Object);
        enumerator.SetupGet(records => records.Current).Returns(Row(null, null));
        enumerator.SetupSequence(records => records.MoveNextAsync())
            .Returns(ValueTask.FromResult(true))
            .Returns(() =>
            {
                var read = pendingRead.Task.WaitAsync(cancellation.Token);
                secondReadStarted.SetResult();
                return new ValueTask<bool>(read);
            });
        enumerator.Setup(records => records.DisposeAsync()).Returns(ValueTask.CompletedTask);
        _repository.Setup(repository => repository.ExportAsync(new OrderSearchCriteria(), cancellation.Token))
            .Returns(orders.Object);

        var export = _service.ExportAsync(new(), cancellation.Token);
        Assert.Same(secondReadStarted.Task, await Task.WhenAny(secondReadStarted.Task, export));
        cancellation.Cancel();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.True(export.IsCanceled);
        enumerator.Verify(records => records.DisposeAsync(), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportDisposesTheEnumeratorAndFailsWithoutReturningPartialCsv(bool invalidTimestamp)
    {
        var databaseError = new InvalidOperationException("Database failed while reading orders");
        var disposed = false;
        _repository.Setup(repository => repository.ExportAsync(new OrderSearchCriteria(), CancellationToken.None)).Returns(ReadOrders());

        if (invalidTimestamp)
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _service.ExportAsync(new(), CancellationToken.None));
        }
        else
        {
            Assert.Same(databaseError, await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ExportAsync(new(), CancellationToken.None)));
        }

        Assert.True(disposed);

        async IAsyncEnumerable<OrderSearchRecord> ReadOrders()
        {
            try
            {
                await Task.CompletedTask;
                yield return Row(null, null);
                if (invalidTimestamp)
                {
                    yield return Row(null, null) with { ReceivedUtc = DateTime.MinValue };
                }

                throw databaseError;
            }
            finally
            {
                disposed = true;
            }
        }
    }

    private static List<string[]> ReadCsvRows(CsvReader csv)
    {
        var rows = new List<string[]>();
        while (csv.Read())
        {
            rows.Add(Enumerable.Range(0, csv.FieldCount).Select(csv.GetString).ToArray());
        }

        return rows;
    }

    private Moq.Language.Flow.ISetup<IOrderQueryRepository, Task<OrderSearchPage>> SetupSearch() =>
        _repository.Setup(repository => repository.SearchAsync(It.IsAny<OrderSearchCriteria>(), It.IsAny<int>(),
            It.IsAny<int>(), It.IsAny<OrderSearchSortField>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()));

    private async Task<IEnumerable<string>> RunReportAsync(bool filters, CancellationToken cancellationToken = default) => filters
        ? (await _service.GetSearchJudgesAsync(cancellationToken)).AssignedJudges.Select(option => option.DisplayName)
        : (await _service.SearchAsync(new(), cancellationToken)).Records.Select(row => row.JudgeName);

    private static OrderSearchRecord Row(int? judgeId, string? name) =>
        new(OrderId, null, judgeId, name, null, null, null, null, null, null, null, null, null, null, null);

    private static IEnumerable<PersonSearchItem> BrokenListing()
    {
        yield return new PersonSearchItem { PersonId = 7, FullName = "Partial result" };
        throw new TimeoutException("PCSS response body");
    }

    private static DateOnly? ParseDate(string? date) => date is null ? null : DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTime? ParseUtc(string? date) => date is null ? null : DateTimeOffset.Parse(date, CultureInfo.InvariantCulture).UtcDateTime;
}
