#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CsvHelper;
using FluentValidation;
using JCCommon.Clients.LookupCodeServices;
using LazyCache;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;
using Scv.Api.Controllers;
using Scv.Api.Infrastructure.Authentication;
using Scv.Api.Infrastructure.Authorization;
using Scv.Api.Infrastructure.Mappings;
using Scv.Api.Infrastructure.Middleware;
using Scv.Api.Models;
using Scv.Api.Processors;
using Scv.Api.Services;
using Scv.Api.Validators.Order;
using Scv.Core.ContractResolver;
using Scv.Core.Helpers;
using Scv.Core.Infrastructure;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models.AccessControlManagement;
using Scv.Models.Order;
using Xunit;
using PersonSearchItem = PCSSCommon.Models.PersonSearchItem;

namespace tests.api.Controllers;

public sealed class OrdersSearchEndpointTests
{
    private const string OrderId = "abcdef0123456789abcdef01";
    private const string SearchPath = "/api/orders/search";
    private const string JudgesPath = "/api/orders/search/judges";
    private const string ExportPath = "/api/orders/search/export";
    private const string AdminDetailsPath = "/api/orders/admin/";
    private const string CodesPath = "/api/codes/orders/";
    private const int CurrentJudge = 7;
    private const string ReassignmentJudgesPath = "/api/orders/admin/reassignment/judges";
    private const string ReassignmentBody = """{"judgeId":21}""";

    [Theory]
    [InlineData(null, StatusCodes.Status401Unauthorized)]
    [InlineData(CsoPolicies.AuthenticationScheme, StatusCodes.Status401Unauthorized, Permission.VIEW_ORDER_ADMIN_DETAILS)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden, Permission.SEARCH_ORDERS)]
    [InlineData(OpenIdConnectDefaults.AuthenticationScheme, StatusCodes.Status403Forbidden, Permission.VIEW_ORDERS_DASHBOARD)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden, Permission.EXPORT_ORDERS,
        Permission.VIEW_OTHER_JUDGE_SCHEDULE, Permission.REASSIGN_ORDERS, Permission.DELETE_ORDERS)]
    public async Task AdministrativeDetailsRequireTheDedicatedPermissionAndProviderAuthentication(
        string? scheme, int expectedStatus, params string[] permissions)
    {
        await using var api = new OrdersEndpoint();
        var principal = scheme is null ? null : User(scheme, permissions);

        Assert.Equal(expectedStatus, (await api.GetAsync(AdminDetailsPath + OrderId, principal)).Status);
        api.Repository.VerifyNoOtherCalls();
        api.Legacy.VerifyNoOtherCalls();
        api.Judges.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, OrderStatus.OrderMade)]
    [InlineData(OpenIdConnectDefaults.AuthenticationScheme, (OrderStatus)99)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, OrderStatus.Pending)]
    public async Task AdministrativeDetailsUseOnlyTheMongoIdAndReportAutomaticReassignment(string scheme, OrderStatus status)
    {
        await using var api = new OrdersEndpoint();
        using var cancellation = new CancellationTokenSource();
        var principal = User(scheme, Permission.VIEW_ORDER_ADMIN_DETAILS);
        var received = new DateTime(2000, 1, 16, 7, 0, 0, DateTimeKind.Utc);
        api.Repository.Setup(repository => repository.GetByIdAsync(OrderId, cancellation.Token))
            .ReturnsAsync(Record(12, "Historical judge", received) with
            {
                Status = status,
                PriorityCode = "OTHR",
                UpdatedUtc = received.AddMinutes(1),
                ProcessedUtc = received.AddMinutes(2)
            });

        var response = await api.GetAsync(AdminDetailsPath + OrderId, principal, $"?judgeId={CurrentJudge}", cancellation.Token);

        Assert.Equal(StatusCodes.Status200OK, response.Status);
        Assert.Contains("no-store", response.CacheControl);
        using var json = JsonDocument.Parse(response.Body);
        var details = json.RootElement;
        Assert.Equal(16, details.EnumerateObject().Count());
        Assert.Equal(OrderId, details.GetProperty("orderId").GetString());
        Assert.Equal(12, details.GetProperty("judgeId").GetInt32());
        Assert.Equal("Historical judge", details.GetProperty("judgeName").GetString());
        var serializedStatus = details.GetProperty("status");
        if (Enum.IsDefined(status))
        {
            Assert.Equal(status.ToString(), serializedStatus.GetString());
        }
        else
        {
            Assert.Equal((int)status, serializedStatus.GetInt32());
        }

        var remaining = details.GetProperty("automaticReassignmentDaysRemaining");
        if (status == OrderStatus.Pending)
        {
            Assert.Equal(0, remaining.GetInt32());
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, remaining.ValueKind);
        }
        Assert.False(details.TryGetProperty("persistedJudgeName", out _));
        api.Repository.VerifyAll();
        api.Repository.VerifyNoOtherCalls();
        api.Legacy.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AdministrativeDetailsDistinguishInvalidAndMissingIds()
    {
        await using var api = new OrdersEndpoint();
        var principal = User(SiteMinderAuthenticationHandler.SiteMinder, Permission.VIEW_ORDER_ADMIN_DETAILS);
        api.Repository.Setup(repository => repository.GetByIdAsync(OrderId, CancellationToken.None))
            .ReturnsAsync((OrderSearchRecord?)null);

        Assert.Equal(StatusCodes.Status400BadRequest, (await api.GetAsync(AdminDetailsPath + "invalid-id", principal)).Status);
        Assert.Equal(StatusCodes.Status404NotFound, (await api.GetAsync(AdminDetailsPath + OrderId, principal)).Status);
        api.Repository.Verify(repository => repository.GetByIdAsync(OrderId, CancellationToken.None), Times.Once);
        api.Repository.VerifyNoOtherCalls();
        api.Judges.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null, StatusCodes.Status401Unauthorized)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden, Permission.EXPORT_ORDERS)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden, Permission.VIEW_ORDERS_DASHBOARD)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden, Permission.VIEW_OTHER_JUDGE_SCHEDULE)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden, Permission.LOCK_UNLOCK_USERS)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status200OK, Permission.SEARCH_ORDERS, Permission.EXPORT_ORDERS)]
    [InlineData(CsoPolicies.AuthenticationScheme, StatusCodes.Status401Unauthorized)]
    [InlineData(CsoPolicies.AuthenticationScheme, StatusCodes.Status401Unauthorized, Permission.SEARCH_ORDERS, Permission.EXPORT_ORDERS)]
    public async Task BothRoutesEnforceSearchPermission(string? scheme, int expectedStatus, params string[] permissions)
    {
        await using var api = new OrdersEndpoint();
        var principal = scheme is null ? null : User(scheme, permissions);
        if (expectedStatus == StatusCodes.Status200OK)
        {
            api.Repository.Setup(repository => repository.SearchAsync(new OrderSearchCriteria(), 0, 50,
                OrderSearchSortField.Received, true, CancellationToken.None)).ReturnsAsync(new OrderSearchPage([], 0));
            api.Repository.Setup(repository => repository.GetAssignedJudgeOptionsAsync(CancellationToken.None))
                .ReturnsAsync(Array.Empty<AssignedJudgeOption>());
        }

        Assert.Equal(expectedStatus, (await api.GetAsync(SearchPath, principal)).Status);
        Assert.Equal(expectedStatus, (await api.GetAsync(JudgesPath, principal)).Status);
        api.Repository.VerifyAll();
        api.Repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null, StatusCodes.Status401Unauthorized)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden, Permission.SEARCH_ORDERS)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden, Permission.EXPORT_ORDERS)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status403Forbidden, Permission.VIEW_ORDERS_DASHBOARD,
        Permission.VIEW_OTHER_JUDGE_SCHEDULE, Permission.LOCK_UNLOCK_USERS)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status200OK, Permission.SEARCH_ORDERS, Permission.EXPORT_ORDERS)]
    [InlineData(OpenIdConnectDefaults.AuthenticationScheme, StatusCodes.Status200OK, Permission.SEARCH_ORDERS, Permission.EXPORT_ORDERS)]
    [InlineData(CsoPolicies.AuthenticationScheme, StatusCodes.Status401Unauthorized)]
    [InlineData(CsoPolicies.AuthenticationScheme, StatusCodes.Status401Unauthorized, Permission.SEARCH_ORDERS, Permission.EXPORT_ORDERS)]
    public async Task ExportRequiresBothReportingPermissionsAndProviderAuthentication(string? scheme, int expectedStatus,
        params string[] permissions)
    {
        await using var api = new OrdersEndpoint();
        var principal = scheme is null ? null : User(scheme, permissions);
        if (expectedStatus == StatusCodes.Status200OK)
        {
            api.Repository.Setup(repository => repository.ExportAsync(new OrderSearchCriteria(), CancellationToken.None))
                .Returns(AsyncEnumerable.Empty<OrderSearchRecord>());
        }

        var export = await api.GetAsync(ExportPath, principal);

        Assert.Equal(expectedStatus, export.Status);
        if (expectedStatus == StatusCodes.Status200OK)
        {
            Assert.Equal("text/csv; charset=utf-8", export.ContentType);
            var disposition = System.Net.Http.Headers.ContentDispositionHeaderValue.Parse(export.Disposition);
            Assert.Equal("attachment", disposition.DispositionType);
            Assert.Matches(@"^jasper_eorders_export-\d{2}-\d{2}-\d{4}\.csv$", disposition.FileNameStar);
            Assert.Contains("no-store", export.CacheControl);
            using var csv = CsvReader.FromText(export.Body, new CsvReaderOptions { Separator = ',' });
            Assert.Equal(14, csv.Headers.Count);
            Assert.False(csv.Read());
        }

        api.Repository.VerifyAll();
        api.Repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder)]
    [InlineData(OpenIdConnectDefaults.AuthenticationScheme)]
    public async Task SearchPermissionAllowsBothRoutesAcrossJudges(string scheme)
    {
        await using var api = new OrdersEndpoint();
        var principal = User(scheme, Permission.SEARCH_ORDERS);
        var receivedUtc = new DateTime(2026, 1, 16, 7, 0, 0, DateTimeKind.Utc);
        api.Repository.Setup(repository => repository.SearchAsync(new OrderSearchCriteria(), 0, 50,
            OrderSearchSortField.Received, true, CancellationToken.None)).ReturnsAsync(new OrderSearchPage(
            [Record(CurrentJudge, "Judge one", receivedUtc) with
                {
                    PriorityCode = "OTHR", UpdatedUtc = receivedUtc.AddMinutes(1), ProcessedUtc = receivedUtc.AddMinutes(2),
                    ReassignmentNotificationsSent = 3
                },
                Record(12, "Judge two", null) with
                {
                    PackageNumber = null, OrderTypeCode = null, Status = null, SubmitStatus = null, Signed = null
                }], 80));
        api.Repository.Setup(repository => repository.GetAssignedJudgeOptionsAsync(CancellationToken.None))
            .ReturnsAsync(new AssignedJudgeOption[] { new(CurrentJudge, "Judge one"), new(12, "Judge two"), new(14, "Historic judge") });

        var search = await api.GetAsync(SearchPath, principal);
        var judgeOptions = await api.GetAsync(JudgesPath, principal);

        Assert.Equal(StatusCodes.Status200OK, search.Status);
        using var searchJson = JsonDocument.Parse(search.Body);
        Assert.Equal(2, searchJson.RootElement.EnumerateObject().Count());
        Assert.Equal(80, searchJson.RootElement.GetProperty("totalCount").GetInt32());
        var records = searchJson.RootElement.GetProperty("records");
        Assert.Equal(new[] { CurrentJudge, 12 }, records.EnumerateArray().Select(row => row.GetProperty("judgeId").GetInt32()));
        Assert.Equal(OrderId, records[0].GetProperty("orderId").GetString());
        Assert.Equal(40, records[0].GetProperty("packageNumber").GetInt32());
        Assert.Equal("Judge one", records[0].GetProperty("judgeName").GetString());
        Assert.Equal("PSC", records[0].GetProperty("orderTypeCode").GetString());
        Assert.Equal("OTHR", records[0].GetProperty("priorityCode").GetString());
        Assert.Equal("Unapproved", records[0].GetProperty("status").GetString());
        Assert.Equal("Pending", records[0].GetProperty("submitStatus").GetString());
        Assert.False(records[0].GetProperty("signed").GetBoolean());
        Assert.Equal(new DateTimeOffset(2026, 1, 16, 7, 0, 0, TimeSpan.Zero), records[0].GetProperty("receivedUtc").GetDateTimeOffset());
        Assert.Equal(10, records[0].EnumerateObject().Count());
        Assert.Equal(new[] { "judgeId", "judgeName", "orderId" },
            records[1].EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));

        Assert.Equal(StatusCodes.Status200OK, judgeOptions.Status);
        using var judgesJson = JsonDocument.Parse(judgeOptions.Body);
        var judges = judgesJson.RootElement.GetProperty("assignedJudges");
        Assert.Equal(new[] { CurrentJudge, 12, 14 }, judges.EnumerateArray().Select(judge => judge.GetProperty("judgeId").GetInt32()));
        Assert.Equal("Historic judge", judges[2].GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task FormerSearchFiltersRouteIsAbsent()
    {
        await using var api = new OrdersEndpoint();
        var principal = User(SiteMinderAuthenticationHandler.SiteMinder, Permission.SEARCH_ORDERS);

        Assert.Equal(StatusCodes.Status404NotFound, (await api.GetAsync("/api/orders/search/filters", principal)).Status);
        api.Repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null, StatusCodes.Status401Unauthorized)]
    [InlineData(CsoPolicies.AuthenticationScheme, StatusCodes.Status401Unauthorized)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, StatusCodes.Status200OK)]
    [InlineData(OpenIdConnectDefaults.AuthenticationScheme, StatusCodes.Status200OK)]
    public async Task StaticOrderCodesApplyProviderAuthenticationWithoutReportingPermissionOrServiceCalls(string? scheme, int expectedStatus)
    {
        await using var api = new OrdersEndpoint();
        var principal = scheme is null ? null : User(scheme);

        foreach (var route in new[] { "types", "priorities", "statuses", "submit-statuses" })
        {
            Assert.Equal(expectedStatus, (await api.GetAsync(CodesPath + route, principal)).Status);
        }

        api.Repository.VerifyNoOtherCalls();
        api.Judges.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OrderTypeAndPriorityLookupsReturnOrderedDescriptionsAndAcceptedCodes()
    {
        await using var api = new OrdersEndpoint();
        var types = await GetCodesAsync(api, "types");
        var priorities = await GetCodesAsync(api, "priorities");
        var validator = new OrderSearchRequestValidator();

        Assert.Equal(new[] { ("PFA", "Family Order"), ("PFM", "Family Desk Order"),
            ("PSC", "Small Claims Order"), ("PSM", "Small Claims Desk Order") }, types);
        Assert.Equal(new[] { ("PRO", "Protection Orders"), ("CRTD", "Court Directed"),
            ("OTHR", "Other"), (OrderSearchRequest.NoPriority, "No Priority") }, priorities);
        Assert.Equal(CourtListTypeDescriptor.ReportingTypes.Select(type => type.Code), types.Select(type => type.Code));
        Assert.Equal(PriorityTypeDescriptor.PRIORITY_ORDERS.Append(OrderSearchRequest.NoPriority),
            priorities.Select(priority => priority.Code));
        Assert.All(types, type => Assert.True(validator.Validate(new OrderSearchRequest { OrderTypeCode = type.Code }).IsValid));
        Assert.All(priorities, priority => Assert.True(validator.Validate(new OrderSearchRequest { PriorityCode = priority.Code }).IsValid));
        Assert.False(PriorityTypeDescriptor.IsPriority(OrderSearchRequest.NoPriority));
        Assert.Equal(string.Empty, PriorityTypeDescriptor.Describe(OrderSearchRequest.NoPriority));
    }

    [Fact]
    public async Task StatusLookupsReturnEnumNamesAndReportingDescriptions()
    {
        await using var api = new OrdersEndpoint();
        var statuses = await GetCodesAsync(api, "statuses");
        var submitStatuses = await GetCodesAsync(api, "submit-statuses");

        Assert.Equal(Enum.GetNames<OrderStatus>(), statuses.Select(status => status.Code));
        Assert.Contains(("AwaitingDocumentation", "Awaiting Documentation"), statuses);
        Assert.Contains(("OrderMade", "Order Made"), statuses);
        Assert.Contains(("Unapproved", "Unapproved"), statuses);
        Assert.Contains(("Pending", "Pending"), statuses);
        Assert.Contains(("Approved", "Approved"), statuses);
        Assert.Equal(Enum.GetNames<SubmitStatus>(), submitStatuses.Select(status => status.Code));
        Assert.Contains(("Pending", "Pending"), submitStatuses);
        Assert.Contains(("Sending", "Sending"), submitStatuses);
        Assert.Contains(("Submitted", "Submitted"), submitStatuses);
        Assert.Contains(("Error", "Error"), submitStatuses);
    }

    private static async Task<(string Code, string Description)[]> GetCodesAsync(OrdersEndpoint api, string route)
    {
        var response = await api.GetAsync(CodesPath + route, User(SiteMinderAuthenticationHandler.SiteMinder));
        Assert.Equal(StatusCodes.Status200OK, response.Status);
        using var json = JsonDocument.Parse(response.Body);
        return json.RootElement.EnumerateArray().Select(item =>
        {
            var description = item.GetProperty("shortDesc").GetString()!;
            Assert.Equal(description, item.GetProperty("longDesc").GetString());
            return (item.GetProperty("code").GetString()!, description);
        }).ToArray();
    }

    [Theory]
    [InlineData(OrderSearchSortField.PackageNumber, false)]
    [InlineData(OrderSearchSortField.OrderType, false)]
    [InlineData(OrderSearchSortField.OrderType, true)]
    [InlineData(OrderSearchSortField.Priority, false)]
    [InlineData(OrderSearchSortField.Priority, true)]
    public async Task SearchAndExportBindTheSameCombinedCriteriaWithoutUsingTheClientTimezone(OrderSearchSortField sortField,
        bool descending)
    {
        await using var api = new OrdersEndpoint();
        using var cancellation = new CancellationTokenSource();
        var expected = new OrderSearchCriteria
        {
            OrderId = OrderId,
            PackageNumber = 40,
            JudgeId = 12,
            OrderTypeCode = "PSM",
            PriorityCode = "",
            Status = OrderStatus.Unapproved,
            SubmitStatus = SubmitStatus.Pending,
            Signed = false,
            ReceivedFromUtc = new DateTime(2026, 7, 2, 7, 0, 0, DateTimeKind.Utc),
            ReceivedToUtcExclusive = new DateTime(2026, 7, 3, 7, 0, 0, DateTimeKind.Utc)
        };
        api.Repository.Setup(repository => repository.SearchAsync(expected, 20, 20, sortField,
            descending, CancellationToken.None)).ReturnsAsync(new OrderSearchPage([], 0));
        api.Repository.Setup(repository => repository.ExportAsync(expected, cancellation.Token))
            .Returns(new[] { Record(12, "Persisted judge", expected.ReceivedFromUtc) }.ToAsyncEnumerable());
        var query = $"?orderId={OrderId.ToUpperInvariant()}&packageNumber=40&judgeId=12&orderTypeCode=psm"
            + "&priorityCode=NoPriority&status=0&submitStatus=0&signed=false&receivedFrom=2026-07-02"
            + $"&page=2&pageSize=20&sortField={sortField}&descending={descending.ToString().ToLowerInvariant()}";

        var user = User(SiteMinderAuthenticationHandler.SiteMinder, Permission.SEARCH_ORDERS, Permission.EXPORT_ORDERS);
        var export = await api.GetAsync(ExportPath, user, query, cancellation.Token);
        var search = await api.GetAsync(SearchPath, user, query);

        Assert.Equal(StatusCodes.Status200OK, export.Status);
        Assert.Equal(StatusCodes.Status200OK, search.Status);
        using var csv = CsvReader.FromText(export.Body, new CsvReaderOptions { Separator = ',' });
        Assert.True(csv.Read());
        Assert.Equal(OrderId, csv.GetString("ID"));
        Assert.Equal("2026-07-02 00:00:00 -07:00", csv.GetString("Received Date/Time"));
        Assert.False(csv.Read());
        api.Repository.Verify(repository => repository.SearchAsync(expected, 20, 20, sortField,
            descending, CancellationToken.None), Times.Once);
        api.Repository.Verify(repository => repository.ExportAsync(expected, cancellation.Token), Times.Once);
        api.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OnlySearchEnforcesMaximumPageSize()
    {
        await using var api = new OrdersEndpoint();
        var user = User(SiteMinderAuthenticationHandler.SiteMinder, Permission.SEARCH_ORDERS, Permission.EXPORT_ORDERS);
        api.Repository.Setup(repository => repository.SearchAsync(new OrderSearchCriteria(), 100, 100,
            OrderSearchSortField.Received, true, CancellationToken.None)).ReturnsAsync(new OrderSearchPage([], 0));
        api.Repository.Setup(repository => repository.ExportAsync(new OrderSearchCriteria(), CancellationToken.None))
            .Returns(AsyncEnumerable.Empty<OrderSearchRecord>());

        var atLimit = await api.GetAsync(SearchPath, user, "?page=2&pageSize=100");
        var overLimit = await api.GetAsync(SearchPath, user, "?page=2&pageSize=101");
        var export = await api.GetAsync(ExportPath, user, "?page=2&pageSize=101");

        Assert.Equal(StatusCodes.Status200OK, atLimit.Status);
        Assert.Equal(StatusCodes.Status400BadRequest, overLimit.Status);
        using var errors = JsonDocument.Parse(overLimit.Body);
        Assert.Contains("100", Assert.Single(errors.RootElement.EnumerateArray()).GetString());
        Assert.Equal(StatusCodes.Status200OK, export.Status);
        api.Repository.VerifyAll();
        api.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExportDatabaseFailureReturnsAnErrorWithoutAnAttachment()
    {
        await using var api = new OrdersEndpoint();
        var orders = new Mock<IAsyncEnumerable<OrderSearchRecord>>();
        var enumerator = new Mock<IAsyncEnumerator<OrderSearchRecord>>();
        orders.Setup(records => records.GetAsyncEnumerator(CancellationToken.None)).Returns(enumerator.Object);
        enumerator.Setup(records => records.MoveNextAsync())
            .Returns(() => ValueTask.FromException<bool>(new IOException("Database read failed")));
        enumerator.Setup(records => records.DisposeAsync()).Returns(ValueTask.CompletedTask);
        api.Repository.Setup(repository => repository.ExportAsync(new OrderSearchCriteria(), CancellationToken.None))
            .Returns(orders.Object);
        var user = User(SiteMinderAuthenticationHandler.SiteMinder, Permission.SEARCH_ORDERS, Permission.EXPORT_ORDERS);

        var response = await api.GetAsync(ExportPath, user);

        Assert.Equal(StatusCodes.Status500InternalServerError, response.Status);
        Assert.Equal("application/json", response.ContentType);
        Assert.Empty(response.Disposition);
        enumerator.Verify(records => records.MoveNextAsync(), Times.Once);
        api.Repository.VerifyAll();
        api.Repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("orderId=bad-id")]
    [InlineData("orderId=")]
    [InlineData("packageNumber=1.5")]
    [InlineData("judgeId=unknown")]
    [InlineData("orderTypeCode=PF")]
    [InlineData("priorityCode=High")]
    [InlineData("status=42")]
    [InlineData("status=Pending,Approved")]
    [InlineData("status=Pending&status=Approved")]
    [InlineData("submitStatus=unknown")]
    [InlineData("submitStatus=Sending,Submitted")]
    [InlineData("signed=1")]
    [InlineData("signed=")]
    [InlineData("receivedFrom=")]
    [InlineData("receivedTo=2026-02-30")]
    [InlineData("receivedFrom=2026-07-02&receivedTo=2026-07-01")]
    [InlineData("receivedFrom=9999-12-31")]
    [InlineData("receivedTo=9999-12-31")]
    [InlineData("page=0")]
    [InlineData("pageSize=-1")]
    [InlineData("page=2147483647&pageSize=50")]
    [InlineData("sortField=JudgeName")]
    [InlineData("sortField=99")]
    [InlineData("sortField=OrderId,PackageNumber")]
    [InlineData("descending=up")]
    public async Task InvalidSearchAndExportValuesReturnBadRequestWithoutQueryingOrders(string query)
    {
        await using var api = new OrdersEndpoint();
        var user = User(SiteMinderAuthenticationHandler.SiteMinder, Permission.SEARCH_ORDERS, Permission.EXPORT_ORDERS);
        var search = await api.GetAsync(SearchPath, user, $"?{query}");
        var export = await api.GetAsync(ExportPath, user, $"?{query}");

        Assert.Equal(StatusCodes.Status400BadRequest, search.Status);
        Assert.Equal(StatusCodes.Status400BadRequest, export.Status);
        Assert.Empty(export.Disposition);
        api.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExistingListAndIdRoutesStillUseTheJudgeFacingService()
    {
        await using var api = new OrdersEndpoint();
        var principal = User(SiteMinderAuthenticationHandler.SiteMinder);
        api.Legacy.Setup(service => service.GetJudgeOrdersAsync(CurrentJudge)).ReturnsAsync(Array.Empty<OrderViewDto>());
        api.Legacy.Setup(service => service.GetOrderByIdAsync(OrderId, CurrentJudge)).ReturnsAsync(new OrderViewDto());

        Assert.Equal(StatusCodes.Status200OK, (await api.GetAsync("/api/orders", principal)).Status);
        Assert.Equal(StatusCodes.Status200OK, (await api.GetAsync($"/api/orders/{OrderId}", principal)).Status);
        Assert.Equal(StatusCodes.Status400BadRequest, (await api.GetAsync("/api/orders/invalid-id", principal)).Status);
        api.Legacy.Verify(service => service.GetJudgeOrdersAsync(CurrentJudge), Times.Once);
        api.Legacy.Verify(service => service.GetOrderByIdAsync(OrderId, CurrentJudge), Times.Once);
        api.Repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(Permission.VIEW_ORDER_ADMIN_DETAILS)]
    [InlineData(Permission.SEARCH_ORDERS)]
    [InlineData("")]
    public async Task ReassignmentRequiresItsOwnPermission(string permission)
    {
        await using var api = new OrdersEndpoint();
        var user = User(OpenIdConnectDefaults.AuthenticationScheme, permission);

        Assert.Equal(403, (await api.GetAsync(ReassignmentJudgesPath, user)).Status);
        Assert.Equal(403, (await api.GetAsync(AdminDetailsPath + OrderId + "/assignment",
            user, method: HttpMethods.Patch, jsonBody: ReassignmentBody)).Status);
        api.Legacy.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReassignmentUsesTheAuthenticatedJasperIdAndIgnoresClientIdentity()
    {
        const string administratorId = "abcdef0123456789abcdef02";
        const string body = """{"judgeId":21,"administratorUserId":"client","administratorName":"Client Name"}""";
        await using var api = new OrdersEndpoint();
        var user = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(CustomClaimTypes.Groups, "judiciary"),
            new Claim(CustomClaimTypes.IsActive, "true"),
            new Claim(CustomClaimTypes.UserId, administratorId),
            new Claim(ClaimTypes.NameIdentifier, "identity-provider-subject"),
            new Claim(CustomClaimTypes.Permission, Permission.REASSIGN_ORDERS)
        ], TokenValidationParameters.DefaultAuthenticationType));
        api.Users.Setup(service => service.GetByIdWithPermissionsAsync(administratorId))
            .ReturnsAsync(new UserDto { IsActive = true, Permissions = [Permission.REASSIGN_ORDERS] });
        api.Legacy.Setup(service => service.GetReassignmentJudgesAsync(default))
            .ReturnsAsync(OperationResult<OrderReassignmentJudge[]>.Success([new(21, "Active Judge")]));
        api.Legacy.Setup(service => service.ReassignOrderAsync(OrderId, new(21), administratorId, default))
            .ReturnsAsync(OperationResult<OrderReassignmentResponse>.Success(new(21, "Active Judge")));

        var judges = await api.GetAsync(ReassignmentJudgesPath, user);
        var response = await api.GetAsync(AdminDetailsPath + OrderId + "/assignment", user, "?judgeId=987",
            method: HttpMethods.Patch, jsonBody: body);

        Assert.Equal(200, judges.Status);
        Assert.Contains("Active Judge", judges.Body);
        Assert.Equal(200, response.Status);
        using var json = JsonDocument.Parse(response.Body);
        Assert.Equal(21, json.RootElement.GetProperty("judgeId").GetInt32());
        Assert.Equal("Active Judge", json.RootElement.GetProperty("judgeName").GetString());
        api.Legacy.VerifyAll();
    }

    [Theory]
    [InlineData("invalid", ReassignmentBody)]
    [InlineData("", ReassignmentBody)]
    [InlineData(OrderId, """{"judgeId":0}""")]
    [InlineData(OrderId, "{}")]
    public async Task ReassignmentRejectsMalformedRequestsBeforeCallingTheService(string id, string body)
    {
        await using var api = new OrdersEndpoint();
        var user = User(OpenIdConnectDefaults.AuthenticationScheme, Permission.REASSIGN_ORDERS);

        var response = await api.GetAsync(AdminDetailsPath + id + "/assignment", user,
            method: HttpMethods.Patch, jsonBody: body);

        Assert.Equal(id.Length == 0 ? 404 : 400, response.Status);
        api.Legacy.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Order not found.", 404)]
    [InlineData("Only pending orders with pending submission can be reassigned.", 400)]
    [InlineData("The active judge listing is unavailable.", 503)]
    public async Task ReassignmentDistinguishesMissingIneligibleAndUnavailableOrders(string error, int status)
    {
        await using var api = new OrdersEndpoint();
        var user = User(SiteMinderAuthenticationHandler.SiteMinder, Permission.REASSIGN_ORDERS);
        api.Legacy.Setup(service => service.ReassignOrderAsync(OrderId, new(21), null, default))
            .ReturnsAsync(OperationResult<OrderReassignmentResponse>.Failure(error));

        var response = await api.GetAsync(AdminDetailsPath + OrderId + "/assignment", user,
            method: HttpMethods.Patch, jsonBody: ReassignmentBody);

        Assert.Equal(status, response.Status);
    }

    [Theory]
    [InlineData(null, 401)]
    [InlineData(CsoPolicies.AuthenticationScheme, 401, Permission.DELETE_ORDERS)]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder, 403, Permission.VIEW_ORDER_ADMIN_DETAILS)]
    [InlineData(OpenIdConnectDefaults.AuthenticationScheme, 403, Permission.REASSIGN_ORDERS)]
    [InlineData(OpenIdConnectDefaults.AuthenticationScheme, 403)]
    public async Task AdministrativeDeletionRequiresProviderAuthenticationAndDeletePermission(
        string? scheme, int expectedStatus, params string[] permissions)
    {
        await using var api = new OrdersEndpoint();
        var principal = scheme is null ? null : User(scheme, permissions);

        var response = await api.GetAsync(AdminDetailsPath + OrderId, principal, method: HttpMethods.Delete);

        Assert.Equal(expectedStatus, response.Status);
        api.Legacy.VerifyNoOtherCalls();
        api.Repository.VerifyNoOtherCalls();
        api.Judges.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(SiteMinderAuthenticationHandler.SiteMinder)]
    [InlineData(OpenIdConnectDefaults.AuthenticationScheme)]
    public async Task AdministrativeDeletionUsesTheAuthenticatedJasperIdAndOnlyTheRouteOrderId(string scheme)
    {
        const string administratorId = "abcdef0123456789abcdef02";
        const string body = """{"id":"other-order","administratorUserId":"client","judgeId":987}""";
        await using var api = new OrdersEndpoint();
        using var cancellation = new CancellationTokenSource();
        var user = User(scheme, Permission.DELETE_ORDERS);
        var identity = Assert.IsType<ClaimsIdentity>(user.Identity);
        identity.RemoveClaim(identity.FindFirst(CustomClaimTypes.JudgeId)!);
        identity.AddClaim(new Claim(CustomClaimTypes.UserId, administratorId));
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, "identity-provider-subject"));
        api.Users.Setup(service => service.GetByIdWithPermissionsAsync(administratorId))
            .ReturnsAsync(new UserDto { IsActive = true, Permissions = [Permission.DELETE_ORDERS] });
        api.Legacy.Setup(service => service.DeleteAdminOrderAsync(OrderId, administratorId, cancellation.Token))
            .ReturnsAsync(true);

        var response = await api.GetAsync(AdminDetailsPath + OrderId, user, "?judgeId=987&administratorUserId=client",
            cancellation.Token, HttpMethods.Delete, body);

        Assert.Equal(204, response.Status);
        Assert.Empty(response.Body);
        api.Legacy.Verify(service => service.DeleteAdminOrderAsync(OrderId, administratorId, cancellation.Token), Times.Once);
        api.Legacy.VerifyNoOtherCalls();
        api.Repository.VerifyNoOtherCalls();
        api.Judges.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("invalid", 400, false)]
    [InlineData(OrderId, 404, false)]
    [InlineData(OrderId, 500, false)]
    [InlineData(OrderId, 500, true)]
    public async Task AdministrativeDeletionDistinguishesInvalidMissingAndFailedOrders(
        string id, int expectedStatus, bool readFailure)
    {
        const string databaseError = "Internal database details";
        await using var api = new OrdersEndpoint();
        var user = User(SiteMinderAuthenticationHandler.SiteMinder, Permission.DELETE_ORDERS);
        if (expectedStatus == 404)
        {
            api.Legacy.Setup(service => service.DeleteAdminOrderAsync(id, null, default)).ReturnsAsync(false);
        }
        else if (expectedStatus == 500)
        {
            api.Legacy.Setup(service => service.DeleteAdminOrderAsync(id, null, default))
                .ThrowsAsync(readFailure
                    ? new InvalidOperationException(databaseError)
                    : new DbUpdateException(databaseError));
        }

        var response = await api.GetAsync(AdminDetailsPath + id, user, method: HttpMethods.Delete);

        Assert.Equal(expectedStatus, response.Status);
        Assert.DoesNotContain(databaseError, response.Body);
        api.Legacy.Verify(service => service.DeleteAdminOrderAsync(id, null, default),
            expectedStatus == 400 ? Times.Never() : Times.Once());
        api.Legacy.VerifyNoOtherCalls();
    }

    private static ClaimsPrincipal User(string scheme, params string[] permissions)
    {
        var claims = new List<Claim>
        {
            new(CustomClaimTypes.IsActive, "true"), new(CustomClaimTypes.JudgeId, CurrentJudge.ToString()),
            new(CustomClaimTypes.Groups, "judiciary")
        };
        claims.AddRange(permissions.Where(code => code.Length > 0).Select(code => new Claim(CustomClaimTypes.Permission, code)));
        var authenticationType = scheme == OpenIdConnectDefaults.AuthenticationScheme ? TokenValidationParameters.DefaultAuthenticationType : scheme;
        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType));
    }

    private static OrderSearchRecord Record(int judgeId, string name, DateTime? receivedUtc) =>
        new(OrderId, 40, judgeId, name, "PSC", null, OrderStatus.Unapproved, SubmitStatus.Pending, false,
            receivedUtc, null, null, "File number", "Style of cause", "Location");

    private sealed class OrdersEndpoint : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly RequestDelegate _pipeline;
        public Mock<IOrderQueryRepository> Repository { get; } = new(MockBehavior.Strict);
        public Mock<IOrderService> Legacy { get; } = new(MockBehavior.Strict);
        public Mock<IJudgeService> Judges { get; } = new(MockBehavior.Strict);
        public Mock<IUserService> Users { get; } = new();

        public OrdersEndpoint()
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(OrdersController).Assembly.GetName().Name
            });
            builder.Services.AddControllers().AddNewtonsoftJson(options =>
            {
                options.SerializerSettings.ContractResolver = new SafeContractResolver { NamingStrategy = new CamelCaseNamingStrategy() };
                options.SerializerSettings.Converters.Add(new StringEnumConverter());
                options.SerializerSettings.NullValueHandling = NullValueHandling.Ignore;
            });
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddDbContext<ScvDbContext>(options => options.UseInMemoryDatabase(Guid.NewGuid().ToString()));
            builder.Services.AddScvAuthorization();
            // Authenticate CSO requests before the endpoint policy evaluates its provider schemes.
            builder.Services.AddAuthentication(options => options.DefaultAuthenticateScheme = CsoPolicies.AuthenticationScheme)
                .AddScheme<AuthenticationSchemeOptions, RequestAuthenticationHandler>(SiteMinderAuthenticationHandler.SiteMinder, _ => { })
                .AddScheme<AuthenticationSchemeOptions, RequestAuthenticationHandler>(OpenIdConnectDefaults.AuthenticationScheme, _ => { })
                .AddScheme<AuthenticationSchemeOptions, RequestAuthenticationHandler>(CsoPolicies.AuthenticationScheme, _ => { });
            var mappingConfig = new TypeAdapterConfig();
            OrderMapping.Register(mappingConfig);
            builder.Services.AddScoped<IMapper>(_ => new Mapper(mappingConfig));
            builder.Services.AddScoped<IOrderReportingService, OrderReportingService>();
            builder.Services.AddSingleton(Repository.Object);
            builder.Services.AddSingleton(Legacy.Object);
            builder.Services.AddSingleton(Users.Object);
            Judges.Setup(service => service.GetJudges(null, null)).ReturnsAsync(Array.Empty<PersonSearchItem>());
            builder.Services.AddSingleton(Judges.Object);
            builder.Services.AddSingleton(Mock.Of<IValidator<OrderRequestDto>>());
            builder.Services.AddSingleton(Mock.Of<IValidator<OrderReviewDto>>());
            builder.Services.AddSingleton(Mock.Of<IValidator<SupportingDocumentUploadRequest>>());
            builder.Services.AddSingleton(Mock.Of<IFileUploadProcessor>());
            builder.Services.AddScoped<IValidator<OrderSearchRequest>, OrderSearchRequestValidator>();
            builder.Configuration["Caching:LookupExpiryMinutes"] = "5";
            builder.Configuration["ORDER_REASSIGNMENT_THRESHOLD_DAYS"] = "10";
            builder.Configuration["ORDER_MAX_REASSIGNMENT_NOTIFICATIONS"] = "1";
            builder.Services.AddHttpClient<LookupCodeServicesClient>();
            builder.Services.AddSingleton<IAppCache>(new CachingService());
            builder.Services.AddSingleton(Mock.Of<IDocumentCategoryService>());
            builder.Services.AddScoped<LookupService>();
            _app = builder.Build();

            var pipeline = new ApplicationBuilder(_app.Services);
            pipeline.UseMiddleware<ErrorHandlingMiddleware>();
            pipeline.UseRouting();
            pipeline.UseAuthentication();
            pipeline.UseAuthorization();
            pipeline.UseEndpoints(endpoints => endpoints.MapControllers());
            _pipeline = pipeline.Build();
        }

        public async Task<(int Status, string Body, string? ContentType, string Disposition, string CacheControl)> GetAsync(
            string path, ClaimsPrincipal? principal, string query = "", CancellationToken cancellationToken = default,
            string method = "GET", string? jsonBody = null)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            using var body = new MemoryStream();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Items[typeof(RequestAuthenticationHandler)] = principal;
            context.Request.Method = method;
            using var requestBody = new MemoryStream(jsonBody is null ? [] : Encoding.UTF8.GetBytes(jsonBody));
            if (jsonBody != null)
            {
                context.Request.ContentType = "application/json";
                context.Request.ContentLength = requestBody.Length;
                context.Request.Body = requestBody;
            }
            context.Request.Path = path;
            context.Request.QueryString = new QueryString(query);
            context.RequestAborted = cancellationToken;
            context.Request.Headers["X-Timezone"] = "America/Halifax";
            context.Response.Body = body;
            await _pipeline(context);
            body.Position = 0;
            using var reader = new StreamReader(body);
            return (context.Response.StatusCode, await reader.ReadToEndAsync(), context.Response.ContentType,
                context.Response.Headers.ContentDisposition.ToString(), context.Response.Headers.CacheControl.ToString());
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }

    private sealed class RequestAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public RequestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
            System.Text.Encodings.Web.UrlEncoder encoder) : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var principal = Context.Items[typeof(RequestAuthenticationHandler)] as ClaimsPrincipal;
            var authenticationType = principal?.Identity?.AuthenticationType;
            var expectedType = Scheme.Name == OpenIdConnectDefaults.AuthenticationScheme
                ? TokenValidationParameters.DefaultAuthenticationType
                : Scheme.Name;
            return Task.FromResult(principal is not null && authenticationType == expectedType
                ? AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name))
                : AuthenticateResult.NoResult());
        }
    }
}
