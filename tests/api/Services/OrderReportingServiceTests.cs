#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using PCSSCommon.Models;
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
    private readonly OrderReportingService _service;

    public OrderReportingServiceTests()
    {
        _service = new OrderReportingService(_repository.Object, _judges.Object, _logger.Object);
        _judges.Setup(judges => judges.GetJudges(null, null)).ReturnsAsync(Array.Empty<PersonSearchItem>());
        SetupSearch().ReturnsAsync(new OrderSearchPage([], 0));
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
            OrderId = OrderId.ToUpperInvariant(), PackageNumber = 42, JudgeId = 0, OrderTypeCode = "pfm",
            PriorityCode = OrderSearchRequest.NoPriority, Status = OrderStatus.Unapproved,
            SubmitStatus = SubmitStatus.Pending, Signed = false, Page = 3, PageSize = 20,
            SortField = OrderSearchSortField.SubmitStatus, Descending = false
        }, CancellationToken.None);

        var expected = new OrderSearchCriteria
        {
            OrderId = OrderId, PackageNumber = 42, JudgeId = 0, OrderTypeCode = "PFM", PriorityCode = "",
            Status = OrderStatus.Unapproved, SubmitStatus = SubmitStatus.Pending, Signed = false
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
            PackageNumber = 42, OrderTypeCode = "PSC", PriorityCode = "PRO", Status = OrderStatus.AwaitingDocumentation,
            SubmitStatus = SubmitStatus.Sending, Signed = false, ReceivedUtc = exactLower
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

        var result = await _service.GetFiltersAsync(cancellation.Token);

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

    private Moq.Language.Flow.ISetup<IOrderQueryRepository, Task<OrderSearchPage>> SetupSearch() =>
        _repository.Setup(repository => repository.SearchAsync(It.IsAny<OrderSearchCriteria>(), It.IsAny<int>(),
            It.IsAny<int>(), It.IsAny<OrderSearchSortField>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()));

    private async Task<IEnumerable<string>> RunReportAsync(bool filters, CancellationToken cancellationToken = default) => filters
        ? (await _service.GetFiltersAsync(cancellationToken)).AssignedJudges.Select(option => option.DisplayName)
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
