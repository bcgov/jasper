using LazyCache.Providers;
using LazyCache;
using FluentAssertions;
using MapsterMapper;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Moq.Protected;
using Moq;
using Scv.Api.Infrastructure.Authentication;
using Scv.Api.Services;
using Scv.Core.Helpers;
using Scv.Core.Infrastructure;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models.AccessControlManagement;
using System.Collections.Generic;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Linq.Expressions;
using System.Linq;
using System.Net.Http;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System;
using Xunit;
using ApiException = PCSSCommon.Clients.AuthorizationServices.ApiException;
using EffectiveRoleItem = PCSSCommon.Clients.AuthorizationServices.EffectiveRoleItem;
using IAuthorizationServicesClient = PCSSCommon.Clients.AuthorizationServices.IAuthorizationServicesClient;
using PcssUser = PCSSCommon.Clients.AuthorizationServices.UserItem;
using PersonSearchItem = PCSSCommon.Models.PersonSearchItem;

namespace tests.api.Infrastructure.Authentication;

public class AuthenticationServiceCollectionExtensionTests
{
    private const string UserId = "user-id";
    private const string Email = "user@example.com";
    private const string NativeGuid = "01000000000000000000000000000000";
    private const string EncodedGuid = "AQAAAAAAAAAAAAAAAAAAAA==";
    private readonly Mock<IUserService> _userService = new();
    private readonly Mock<IPcssSyncService> _pcssSyncService = new();

    [Theory]
    [InlineData(PcssSyncOutcome.Synchronized, true)]
    [InlineData(PcssSyncOutcome.Synchronized, false)]
    [InlineData(PcssSyncOutcome.NoAccess, true)]
    public async Task TokenValidated_UsesPersistedAuthorizationForExistingUser(PcssSyncOutcome outcome, bool hasChanges)
    {
        var user = new UserDto { Id = UserId, NativeGuid = NativeGuid, IsActive = true, RoleIds = ["old-role"], GroupIds = ["old-group"] };
        var persisted = outcome == PcssSyncOutcome.NoAccess
            ? new UserDto { Id = UserId, NativeGuid = NativeGuid, IsPendingRegistration = false }
            : new UserDto { Id = UserId, NativeGuid = NativeGuid, IsActive = true, Roles = ["Verified role"], GroupIds = ["verified-group"], JudgeId = 456 };
        _userService.Setup(s => s.GetForPcssSyncAsync(NativeGuid, Email)).ReturnsAsync(user);
        _userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(persisted);
        _userService.Setup(s => s.UpdateFromPcssAsync(user)).ReturnsAsync(OperationResult.Success());
        _pcssSyncService.Setup(s => s.UpdateUserFromPcss(user, CancellationToken.None))
            .Callback<UserDto, CancellationToken>((dto, _) =>
            {
                if (outcome == PcssSyncOutcome.NoAccess)
                {
                    dto.IsActive = false;
                    dto.GroupIds = [];
                    dto.RoleIds = [];
                }
            })
            .ReturnsAsync(new PcssSyncResult(outcome, hasChanges));

        var judges = new Mock<IJudgeService>();
        judges.Setup(s => s.GetJudges(null, null)).ReturnsAsync([
            new PCSSCommon.Models.PersonSearchItem { PersonId = 789, HomeLocationId = 10 },
            new PCSSCommon.Models.PersonSearchItem { PersonId = 456, HomeLocationId = 20 }
        ]);
        using var services = CreateServices(judgeService: judges.Object);
        var context = await ValidateTokenAsync(services, externalJudgeId: "789");

        Assert.Null(context.Result);
        Assert.Equal(UserId, context.Principal.FindFirst(CustomClaimTypes.UserId)?.Value);
        Assert.Equal(persisted.IsActive.ToString(), context.Principal.FindFirst(CustomClaimTypes.IsActive)?.Value);
        if (outcome == PcssSyncOutcome.NoAccess)
        {
            Assert.Null(context.Principal.FindFirst(CustomClaimTypes.Groups));
            Assert.Null(context.Principal.FindFirst(CustomClaimTypes.Role));
            _userService.Verify(s => s.UpdateFromPcssAsync(
                It.Is<UserDto>(dto => !dto.IsActive && dto.GroupIds.Count == 0 && dto.RoleIds.Count == 0)), Times.Once);
        }
        else
        {
            Assert.Equal("verified-group", context.Principal.FindFirst(CustomClaimTypes.Groups)?.Value);
            Assert.Equal("Verified role", context.Principal.FindFirst(CustomClaimTypes.Role)?.Value);
            Assert.Equal("456", context.Principal.FindFirst(CustomClaimTypes.JudgeId)?.Value);
            Assert.Equal("20", context.Principal.FindFirst(CustomClaimTypes.JudgeHomeLocationId)?.Value);
        }

        _userService.Verify(s => s.UpdateFromPcssAsync(user), hasChanges ? Times.Once() : Times.Never());
        _userService.Verify(s => s.GetByIdWithPermissionsAsync(UserId), Times.Once);
    }

    [Fact]
    public async Task TokenValidated_UsesConfiguredJudgeWhenPcssSynchronizationRemovesPersonalMapping()
    {
        var user = new UserDto { Id = UserId, NativeGuid = NativeGuid, IsActive = true, JudgeId = 456 };
        var persisted = new UserDto
        {
            Id = UserId,
            NativeGuid = NativeGuid,
            IsActive = true,
            Roles = ["Judge"],
            GroupIds = ["judiciary"]
        };
        _userService.Setup(s => s.GetForPcssSyncAsync(NativeGuid, Email)).ReturnsAsync(user);
        _userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(persisted);
        _userService.Setup(s => s.UpdateFromPcssAsync(user)).ReturnsAsync(OperationResult.Success());
        _pcssSyncService.Setup(s => s.UpdateUserFromPcss(user, CancellationToken.None))
            .Callback<UserDto, CancellationToken>((dto, _) => dto.JudgeId = null)
            .ReturnsAsync(new PcssSyncResult(PcssSyncOutcome.Synchronized, HasChanges: true));

        using var services = CreateServices();
        var context = await ValidateTokenAsync(services);

        Assert.Null(context.Result);
        Assert.Equal("True", context.Principal.FindFirst(CustomClaimTypes.IsActive)?.Value);
        Assert.Equal("Judge", context.Principal.FindFirst(CustomClaimTypes.Role)?.Value);
        Assert.Equal("123", context.Principal.FindFirst(CustomClaimTypes.JudgeId)?.Value);
        Assert.Equal("1", context.Principal.FindFirst(CustomClaimTypes.JudgeHomeLocationId)?.Value);
    }

    [Theory]
    [InlineData(PcssSyncOutcome.Synchronized, false)]
    [InlineData(PcssSyncOutcome.Synchronized, true)]
    [InlineData(PcssSyncOutcome.NoAccess, false)]
    public async Task TokenValidated_FailsWhenSavingOrReloadingPcssUserFails(PcssSyncOutcome outcome, bool saveSucceeds)
    {
        var user = new UserDto { Id = UserId, NativeGuid = NativeGuid, IsActive = true };
        _userService.Setup(s => s.GetForPcssSyncAsync(NativeGuid, Email)).ReturnsAsync(user);
        _pcssSyncService.Setup(s => s.UpdateUserFromPcss(user, CancellationToken.None))
            .ReturnsAsync(new PcssSyncResult(outcome, true));
        _userService.Setup(s => s.UpdateFromPcssAsync(user)).ReturnsAsync(saveSucceeds
            ? OperationResult.Success() : OperationResult.Failure("Save failed."));
        _userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(saveSucceeds
            ? null : new UserDto { Id = UserId, IsActive = true, Roles = ["Old role"], GroupIds = ["old-group"], JudgeId = 456 });

        using var services = CreateServices();
        var context = await ValidateTokenAsync(services);

        Assert.NotNull(context.Result?.Failure);
        Assert.Null(context.Principal.FindFirst(CustomClaimTypes.UserId));
        _userService.Verify(s => s.GetByIdWithPermissionsAsync(UserId), saveSucceeds ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData("connection")]
    [InlineData("timeout")]
    [InlineData("exception")]
    [InlineData("incomplete roles")]
    [InlineData("group alias")]
    [InlineData("role alias")]
    public async Task TokenValidated_ContinuesUsingStoredGrantsWhenPcssSynchronizationFails(string failure)
    {
        var user = new UserDto
        {
            Id = UserId,
            NativeGuid = NativeGuid,
            IsActive = true,
            IsPendingRegistration = true,
            JudgeId = 456,
            GroupIds = ["judiciary"],
            RoleIds = ["judge"]
        };
        _userService.Setup(s => s.GetForPcssSyncAsync(NativeGuid, Email)).ReturnsAsync(user);
        var persisted = new UserDto
        {
            Id = UserId,
            NativeGuid = NativeGuid,
            IsActive = true,
            IsPendingRegistration = true,
            JudgeId = 456,
            GroupIds = ["judiciary"],
            RoleIds = ["judge"],
            Roles = ["Judge"],
            Permissions = ["Read"]
        };
        _userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(persisted);

        var pcss = new Mock<IPcssAuthorizationService>();
        var lookup = pcss.Setup(s => s.GetUserByGuid(NativeGuid, true));
        var lookupError = failure switch
        {
            "connection" => new HttpRequestException("PCSS unavailable"),
            "timeout" => new TimeoutException(),
            "exception" => new InvalidOperationException("PCSS lookup failed"),
            _ => (Exception)null
        };
        if (lookupError != null)
        {
            lookup.ThrowsAsync(lookupError);
        }
        else
        {
            lookup.ReturnsAsync(new PcssUserMatch(new PcssUser { UserId = 123 }));
        }
        pcss.Setup(s => s.GetPcssUserRoleNames(123, null)).ReturnsAsync(failure == "incomplete roles"
            ? OperationResult<IEnumerable<string>>.Success(null)
            : OperationResult<IEnumerable<string>>.Success([RoleAlias.JUDGE]));
        var groups = new Mock<IGroupService>();
        groups.Setup(s => s.GetGroupsByAliases(It.IsAny<IEnumerable<string>>())).ReturnsAsync(
            failure == "group alias" ? OperationResult<IEnumerable<GroupDto>>.Failure("Missing group alias")
                : OperationResult<IEnumerable<GroupDto>>.Success([new GroupDto { Id = "judiciary", RoleIds = ["judge", "admin"] }]));
        var roleAliases = new Mock<IRepositoryBase<RoleAlias>>();
        roleAliases.Setup(r => r.FindAsync(It.IsAny<Expression<Func<RoleAlias, bool>>>())).ReturnsAsync([]);
        var roleRepo = new Mock<IRepositoryBase<Role>>();
        roleRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<Role, bool>>>())).ReturnsAsync([]);
        var groupRepo = new Mock<IRepositoryBase<Group>>();
        groupRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<Group, bool>>>())).ReturnsAsync([]);
        var judges = new Mock<IJudgeService>();
        judges.Setup(s => s.GetJudges(null, null)).ThrowsAsync(new HttpRequestException("PCSS judges unavailable"));
        var roles = new RoleService(Mock.Of<IAppCache>(), Mock.Of<IMapper>(), Mock.Of<ILogger<RoleService>>(),
            roleRepo.Object, Mock.Of<IPermissionRepository>(), groupRepo.Object, roleAliases.Object);
        var sync = new PcssSyncService(pcss.Object, groups.Object, judges.Object, groupRepo.Object, roleRepo.Object, roles,
            Mock.Of<ILogger<PcssSyncService>>());
        _pcssSyncService.Setup(s => s.UpdateUserFromPcss(user, CancellationToken.None)).Returns(() => sync.UpdateUserFromPcss(user));

        using var services = CreateServices(judgeService: judges.Object);
        var context = await ValidateTokenAsync(services, externalJudgeId: "789");

        Assert.Null(context.Result);
        Assert.Equal(UserId, context.Principal.FindFirst(CustomClaimTypes.UserId)?.Value);
        Assert.Equal("Judge", Assert.Single(context.Principal.FindAll(CustomClaimTypes.Role)).Value);
        Assert.Equal("Read", Assert.Single(context.Principal.FindAll(CustomClaimTypes.Permission)).Value);
        Assert.Equal("456", context.Principal.FindFirst(CustomClaimTypes.JudgeId)?.Value);
        Assert.Equal("1", context.Principal.FindFirst(CustomClaimTypes.JudgeHomeLocationId)?.Value);
        Assert.Equal(new[] { "judge" }, user.RoleIds);
        Assert.Equal(new[] { "judiciary" }, user.GroupIds);
        Assert.True(user.IsActive);
        Assert.True(user.IsPendingRegistration);
        Assert.True(persisted.IsPendingRegistration);
        _userService.Verify(s => s.UpdateFromPcssAsync(It.IsAny<UserDto>()), Times.Never);
        _userService.Verify(s => s.AddAsync(It.IsAny<UserDto>()), Times.Never);
        _userService.Verify(s => s.GetByIdWithPermissionsAsync(UserId), Times.Once);
        judges.Verify(s => s.GetJudges(null, null), Times.Never);
    }

    [Theory]
    [InlineData(true, true, 456, "456")]
    [InlineData(true, true, null, "123")]
    [InlineData(true, true, 0, "123")]
    [InlineData(true, true, -1, "123")]
    [InlineData(false, true, 456, null)]
    [InlineData(false, true, null, null)]
    [InlineData(true, false, 456, null)]
    [InlineData(true, false, null, null)]
    public async Task TokenValidated_UsesOnlyPersistedEligibilityAndClaimsAfterPcssFailure(
        bool isActive, bool hasRoles, int? judgeId, string expectedJudgeClaim)
    {
        var user = new UserDto { Id = UserId, NativeGuid = NativeGuid };
        var persisted = new UserDto
        {
            Id = UserId,
            NativeGuid = NativeGuid,
            IsActive = isActive,
            IsPendingRegistration = true,
            JudgeId = judgeId,
            GroupIds = ["stored-group"],
            RoleIds = ["stored-role"],
            Roles = hasRoles ? ["Stored role"] : [],
            Permissions = ["Stored permission"]
        };
        _userService.Setup(s => s.GetForPcssSyncAsync(NativeGuid, Email)).ReturnsAsync(user);
        _userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(persisted);
        _pcssSyncService.Setup(s => s.UpdateUserFromPcss(user, CancellationToken.None))
            .Callback<UserDto, CancellationToken>((dto, _) =>
            {
                dto.Id = "partial-user";
                dto.IsActive = !isActive;
                dto.IsPendingRegistration = false;
                dto.GroupIds = ["partial-group"];
                dto.Roles = ["Partial role"];
                dto.Permissions = ["Partial permission"];
                dto.JudgeId = 789;
            })
            .ReturnsAsync(new PcssSyncResult(PcssSyncOutcome.Failed, HasChanges: true));

        var judges = new Mock<IJudgeService>();
        using var services = CreateServices(judgeService: judges.Object);
        var context = await ValidateTokenAsync(services, externalJudgeId: "789");

        if (expectedJudgeClaim != null)
        {
            Assert.Null(context.Result);
            Assert.Equal(UserId, context.Principal.FindFirst(CustomClaimTypes.UserId)?.Value);
            Assert.Equal(expectedJudgeClaim, context.Principal.FindFirst(CustomClaimTypes.JudgeId)?.Value);
            Assert.Equal("1", context.Principal.FindFirst(CustomClaimTypes.JudgeHomeLocationId)?.Value);
            Assert.Equal("stored-group", Assert.Single(context.Principal.FindAll(CustomClaimTypes.Groups)).Value);
            Assert.Equal("Stored role", Assert.Single(context.Principal.FindAll(CustomClaimTypes.Role)).Value);
            Assert.Equal("Stored permission", Assert.Single(context.Principal.FindAll(CustomClaimTypes.Permission)).Value);
        }
        else
        {
            Assert.NotNull(context.Result?.Failure);
            Assert.Null(context.Principal.FindFirst(CustomClaimTypes.UserId));
            Assert.Null(context.Principal.FindFirst(CustomClaimTypes.Role));
            Assert.Null(context.Principal.FindFirst(CustomClaimTypes.JudgeId));
            Assert.Null(context.Principal.FindFirst(CustomClaimTypes.JudgeHomeLocationId));
        }

        Assert.True(persisted.IsPendingRegistration);
        _userService.Verify(s => s.GetByIdWithPermissionsAsync(UserId), Times.Once);
        _userService.Verify(s => s.GetByIdWithPermissionsAsync("partial-user"), Times.Never);
        _userService.Verify(s => s.UpdateFromPcssAsync(It.IsAny<UserDto>()), Times.Never);
        judges.Verify(s => s.GetJudges(null, null), Times.Never);
    }

    [Fact]
    public async Task TokenValidated_MismatchedGuidCannotUseStoredAuthorization()
    {
        var user = new UserDto
        {
            Id = UserId,
            NativeGuid = "02000000000000000000000000000000",
            IsActive = true,
            JudgeId = 456,
            Roles = ["Judge"],
            GroupIds = ["judiciary"]
        };
        _userService.Setup(s => s.GetForPcssSyncAsync(NativeGuid, Email)).ReturnsAsync(user);

        using var services = CreateServices();
        var context = await ValidateTokenAsync(services);

        Assert.NotNull(context.Result?.Failure);
        Assert.Null(context.Principal.FindFirst(CustomClaimTypes.UserId));
        _pcssSyncService.Verify(s => s.UpdateUserFromPcss(It.IsAny<UserDto>(), It.IsAny<CancellationToken>()), Times.Never);
        _userService.Verify(s => s.GetByIdWithPermissionsAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task TokenValidated_PersistsNewGuidWhenSynchronizationMadeNoOtherChanges()
    {
        var user = new UserDto { Id = UserId, IsActive = true };
        _userService.Setup(s => s.GetForPcssSyncAsync(NativeGuid, Email)).ReturnsAsync(user);
        _pcssSyncService.Setup(s => s.UpdateUserFromPcss(user, CancellationToken.None)).ReturnsAsync(new PcssSyncResult(PcssSyncOutcome.Synchronized));
        _userService.Setup(s => s.UpdateFromPcssAsync(user)).ReturnsAsync(OperationResult.Success());
        _userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(user);

        using var services = CreateServices();
        var context = await ValidateTokenAsync(services);

        Assert.Null(context.Result);
        _userService.Verify(s => s.UpdateFromPcssAsync(It.Is<UserDto>(dto => dto.NativeGuid == NativeGuid)), Times.Once);
    }

    [Theory]
    [InlineData("{\"sub\":\"user\"}")]
    [InlineData("{\"sub\":\"user\",\"provjud_user_object_guid\":\"invalid\"}")]
    public async Task TokenValidated_FailsWhenKeycloakReturnsNoValidGuid(string userInfo)
    {
        var responseHandler = new Mock<HttpMessageHandler>();
        responseHandler.Protected().Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(userInfo, Encoding.UTF8, "application/json") });
        using var client = new HttpClient(responseHandler.Object);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(nameof(OpenIdConnectEvents))).Returns(client);
        using var services = CreateServices(factory.Object);

        var context = await ValidateTokenAsync(services, encodedGuid: null, email: "user@provincialcourt.bc.ca", accessToken: "test-token");

        Assert.NotNull(context.Result?.Failure);
        factory.Verify(f => f.CreateClient(nameof(OpenIdConnectEvents)), Times.Once);
        responseHandler.Protected().Verify("SendAsync", Times.Once(), ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());
        _userService.Verify(s => s.GetWithPermissionsAsync(It.IsAny<string>()), Times.Never);
        _userService.Verify(s => s.AddAsync(It.IsAny<UserDto>()), Times.Never);
    }

    [Theory]
    [InlineData(true, "Succeeded")]
    [InlineData(false, "ReturnedError")]
    public async Task ValidatePrincipal_LogsRefreshOutcomeWithoutTokenData(bool refreshSucceeds, string outcome)
    {
        const string traceIdentifier = "refresh-trace";
        var responseHandler = new Mock<HttpMessageHandler>();
        responseHandler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(refreshSucceeds ? HttpStatusCode.OK : HttpStatusCode.BadRequest)
            {
                Content = new StringContent(refreshSucceeds
                    ? """{"expires_in":300,"access_token":"private-access","refresh_token":"private-refresh"}"""
                    : """{"error":"invalid_grant","error_description":"private-error"}""", Encoding.UTF8, "application/json")
            });
        using var client = new HttpClient(responseHandler.Object);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(nameof(CookieAuthenticationEvents))).Returns(client);
        var logger = new Mock<ILogger>();
        logger.Setup(l => l.IsEnabled(LogLevel.Debug)).Returns(true);
        using var services = CreateServices(factory.Object, refreshLogger: logger.Object);
        var cookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        var options = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(cookieScheme);
        var httpContext = new DefaultHttpContext { RequestServices = services, TraceIdentifier = traceIdentifier };
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Path = "/api/cases";
        var properties = new AuthenticationProperties();
        properties.StoreTokens([
            new AuthenticationToken { Name = "expires_at", Value = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O", CultureInfo.InvariantCulture) },
            new AuthenticationToken { Name = "refresh_token", Value = "private-original-refresh" }
        ]);
        var ticket = new AuthenticationTicket(CreatePrincipal(EncodedGuid, Email, null), properties, cookieScheme);
        var context = new CookieValidatePrincipalContext(httpContext,
            new AuthenticationScheme(cookieScheme, null, typeof(CookieAuthenticationHandler)), options, ticket);

        await options.Events.ValidatePrincipal(context);

        context.ShouldRenew.Should().Be(refreshSucceeds);
        if (refreshSucceeds)
        {
            properties.GetTokenValue("refresh_token").Should().Be("private-refresh");
        }
        else
        {
            context.Principal.Should().BeNull();
        }
        responseHandler.Protected().Verify("SendAsync", Times.Once(), ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>());
        var events = logger.Invocations
            .Where(i => i.Method.Name == nameof(ILogger.Log) && Equals(i.Arguments[0], LogLevel.Debug) && i.Arguments[3] == null)
            .Select(i => ((IEnumerable<KeyValuePair<string, object>>)i.Arguments[2]).ToDictionary(p => p.Key, p => p.Value))
            .ToArray();
        events.Should().SatisfyRespectively(
            started => started.Should().HaveCount(3).And
                .Contain("{OriginalFormat}", "504 Diagnostic: {Operation} started {TraceIdentifier}"),
            finished => finished.Should().HaveCount(5).And.Contain("Outcome", outcome)
                .And.Contain("{OriginalFormat}", "504 Diagnostic: {Operation} finished {TraceIdentifier} {ElapsedMilliseconds} ms {Outcome}"));
        events.Should().AllSatisfy(e => e.Should().Contain("Operation", "Keycloak token renewal")
            .And.Contain("TraceIdentifier", traceIdentifier));
    }

    [Theory]
    [InlineData(PcssSyncOutcome.Synchronized)]
    [InlineData(PcssSyncOutcome.NoAccess)]
    [InlineData(PcssSyncOutcome.Failed)]
    public async Task TokenValidated_UsesPcssOutcomeBeforeCreatingUser(PcssSyncOutcome outcome)
    {
        var shouldBeActive = outcome == PcssSyncOutcome.Synchronized;
        var persistedUser = new UserDto { Id = UserId, IsActive = shouldBeActive };
        _userService.Setup(s => s.AddAsync(It.IsAny<UserDto>())).ReturnsAsync(OperationResult<UserDto>.Success(persistedUser));
        _userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(persistedUser);
        _pcssSyncService.Setup(s => s.UpdateUserFromPcss(It.IsAny<UserDto>(), CancellationToken.None))
            .Callback<UserDto, CancellationToken>((user, _) => user.IsActive = shouldBeActive)
            .ReturnsAsync(new PcssSyncResult(outcome));

        using var services = CreateServices();
        var context = await ValidateTokenAsync(services);

        if (outcome == PcssSyncOutcome.Failed)
        {
            Assert.NotNull(context.Result?.Failure);
            Assert.Null(context.Principal.FindFirst(CustomClaimTypes.UserId));
            _userService.Verify(s => s.AddAsync(It.IsAny<UserDto>()), Times.Never);
        }
        else
        {
            Assert.Null(context.Result);
            Assert.Equal(UserId, context.Principal.FindFirst(CustomClaimTypes.UserId)?.Value);
            Assert.Equal(shouldBeActive.ToString(), context.Principal.FindFirst(CustomClaimTypes.IsActive)?.Value);
            _userService.Verify(s => s.AddAsync(It.Is<UserDto>(user => user.IsActive == shouldBeActive)), Times.Once);
        }
    }

    [Theory]
    [InlineData("user@idir")]
    [InlineData("user@vc")]
    public async Task TokenValidated_PreservesNonPcssAuthorization(string preferredUsername)
    {
        const string email = "user@provincialcourt.bc.ca";
        _userService.Setup(s => s.GetWithPermissionsAsync(email))
            .ReturnsAsync(new UserDto { Id = UserId, IsActive = true, Roles = ["Manual role"] });
        using var services = CreateServices();

        var context = await ValidateTokenAsync(services, encodedGuid: null, email: email, preferredUsername: preferredUsername);

        Assert.Null(context.Result);
        Assert.Equal("Manual role", context.Principal.FindFirst(CustomClaimTypes.Role)?.Value);
        Assert.Equal("123", context.Principal.FindFirst(CustomClaimTypes.JudgeId)?.Value);
        Assert.Equal("1", context.Principal.FindFirst(CustomClaimTypes.JudgeHomeLocationId)?.Value);
        _pcssSyncService.Verify(s => s.UpdateUserFromPcss(It.IsAny<UserDto>(), It.IsAny<CancellationToken>()), Times.Never);
        _userService.Verify(s => s.UpdateFromPcssAsync(It.IsAny<UserDto>()), Times.Never);
    }

    [Theory]
    [InlineData("", "/", "pcss_authorization_failed")]
    [InlineData("/jasper/test", "/jasper/test/", "pcss_authorization_failed")]
    [InlineData("", "/", "authentication_failed")]
    [InlineData("/jasper/test", "/jasper/test/", "authentication_failed")]
    [InlineData("//untrusted.example", "/", "authentication_failed")]
    public async Task OidcCallback_RedirectsOnFailureWithoutIssuingTicket(string pathBase, string frontendPath, string expectedError)
    {
        var isPcssFailure = expectedError == "pcss_authorization_failed";
        using var services = CreateServices();
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        var httpContext = new DefaultHttpContext { RequestServices = provider };
        httpContext.Request.Scheme = "https";
        httpContext.Request.PathBase = new PathString(pathBase);
        httpContext.Request.Path = "/api/auth/signin-oidc";
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.QueryString = new QueryString("?code=callback&redirectUri=https%3A%2F%2Funtrusted.example%2F");
        var cookieOptions = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var staleTicket = new AuthenticationTicket(CreatePrincipal(EncodedGuid, Email, null), CookieAuthenticationDefaults.AuthenticationScheme);
        httpContext.Request.Headers.Cookie = $"SCV={cookieOptions.TicketDataFormat.Protect(staleTicket)}";

        var options = GetOidcOptions(provider);
        var ticketReceived = false;
        options.Events.OnTicketReceived = _ =>
        {
            ticketReceived = true;
            return Task.CompletedTask;
        };
        if (isPcssFailure)
        {
            _pcssSyncService.Setup(s => s.UpdateUserFromPcss(It.IsAny<UserDto>(), CancellationToken.None))
                .ReturnsAsync(new PcssSyncResult(PcssSyncOutcome.Failed));
            // Supply the token-validation failure at the protocol event without calling Keycloak.
            options.Events.OnMessageReceived = async message =>
            {
                var properties = new AuthenticationProperties { RedirectUri = "https://untrusted.example/" };
                var token = new TokenValidatedContext(httpContext, message.Scheme, options, CreatePrincipal(EncodedGuid, Email, null), properties);
                await options.Events.TokenValidated(token);
                Assert.NotNull(token.Result?.Failure);
                message.Fail(token.Result.Failure);
            };
        }

        var handler = await provider.GetRequiredService<IAuthenticationHandlerProvider>()
            .GetHandlerAsync(httpContext, OpenIdConnectDefaults.AuthenticationScheme);
        Assert.True(await Assert.IsAssignableFrom<IAuthenticationRequestHandler>(handler).HandleRequestAsync());

        Assert.False(ticketReceived);
        Assert.Equal(StatusCodes.Status302Found, httpContext.Response.StatusCode);
        Assert.Equal(frontendPath + "?authError=" + expectedError, httpContext.Response.Headers.Location.ToString());
        if (isPcssFailure)
        {
            Assert.Contains(httpContext.Response.Headers.SetCookie, cookie => cookie.StartsWith("SCV=;") && cookie.Contains("expires=", StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            Assert.DoesNotContain(httpContext.Response.Headers.SetCookie, cookie => cookie.StartsWith("SCV="));
        }
        _userService.Verify(s => s.AddAsync(It.IsAny<UserDto>()), Times.Never);
    }

    [Theory]
    [InlineData("pcss_authorization_failed", true)]
    [InlineData("authentication_failed", true)]
    [InlineData(null, false)]
    public async Task OidcChallenge_BlocksAutomaticRetryAndAllowsCleanReturnUrl(string authError, bool blocksRetry)
    {
        using var services = CreateServices();
        var httpContext = new DefaultHttpContext { RequestServices = services };
        httpContext.Request.Path = "/api/auth/login";
        httpContext.Request.PathBase = "/jasper";
        var returnUrl = "https://app.example.com/jasper/";
        if (authError != null)
        {
            returnUrl += "?authError=" + authError;
        }
        httpContext.Request.QueryString = QueryString.Create("redirectUri", returnUrl);
        httpContext.Request.Headers["X-Forwarded-Host"] = "app.example.com";
        httpContext.Request.Headers["X-Forwarded-Port"] = "443";
        httpContext.Request.Headers["X-Base-Href"] = "/jasper/";
        var options = GetOidcOptions(services);
        var redirect = new RedirectContext(httpContext, CreateScheme(), options, new AuthenticationProperties())
        {
            ProtocolMessage = new OpenIdConnectMessage { RequestType = OpenIdConnectRequestType.Authentication }
        };

        await options.Events.RedirectToIdentityProvider(redirect);

        Assert.Equal(blocksRetry, redirect.Handled);
        if (blocksRetry)
        {
            Assert.Equal(StatusCodes.Status401Unauthorized, httpContext.Response.StatusCode);
        }
        else
        {
            Assert.Equal("https://app.example.com/jasper/api/auth/signin-oidc", redirect.ProtocolMessage.RedirectUri);
        }
    }

    private ServiceProvider CreateServices(IHttpClientFactory httpClientFactory = null, IJudgeService judgeService = null,
        ILogger refreshLogger = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Keycloak:Authority"] = "https://identity.example.com",
            ["Keycloak:Client"] = "jasper",
            ["Keycloak:Secret"] = "test-secret",
            ["Keycloak:PresReqConfId"] = "test-config",
            ["TokenRefreshThreshold"] = "00:05:00",
            ["MONGODB_CONNECTION_STRING"] = "configured",
            ["Request:PartId"] = "1",
            ["Request:AgencyIdentifierId"] = "1",
            ["PCSS:JudgeId"] = "123",
            ["PCSS:JudgeHomeLocationId"] = "1"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        if (refreshLogger != null)
        {
            var loggerFactory = new Mock<ILoggerFactory>();
            loggerFactory.Setup(f => f.CreateLogger(It.IsAny<string>())).Returns(NullLogger.Instance);
            loggerFactory.Setup(f => f.CreateLogger("OnValidatePrincipal")).Returns(refreshLogger);
            services.AddSingleton(loggerFactory.Object);
        }
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddSingleton<IConfiguration>(configuration);
        if (httpClientFactory != null)
        {
            services.AddSingleton(httpClientFactory);
        }
        if (judgeService != null)
        {
            services.AddSingleton(judgeService);
        }
        services.AddSingleton(_userService.Object);
        services.AddSingleton(_pcssSyncService.Object);
        services.AddScvAuthentication(Mock.Of<IWebHostEnvironment>(), configuration);
        return services.BuildServiceProvider();
    }

    private static async Task<TokenValidatedContext> ValidateTokenAsync(IServiceProvider services, string encodedGuid = EncodedGuid,
        string email = Email, string preferredUsername = null, string accessToken = null, string externalJudgeId = null)
    {
        var options = GetOidcOptions(services);
        var httpContext = new DefaultHttpContext { RequestServices = services };
        var principal = CreatePrincipal(encodedGuid, email, preferredUsername);
        if (externalJudgeId != null)
        {
            ((ClaimsIdentity)principal.Identity).AddClaim(new Claim(CustomClaimTypes.ExternalJudgeId, externalJudgeId));
        }
        var context = new TokenValidatedContext(httpContext, CreateScheme(), options, principal, new AuthenticationProperties())
        {
            TokenEndpointResponse = new OpenIdConnectMessage { AccessToken = accessToken }
        };
        await options.Events.TokenValidated(context);
        return context;
    }

    private static OpenIdConnectOptions GetOidcOptions(IServiceProvider services)
        => services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);

    private static AuthenticationScheme CreateScheme()
        => new(OpenIdConnectDefaults.AuthenticationScheme, null, typeof(OpenIdConnectHandler));

    private static ClaimsPrincipal CreatePrincipal(string encodedGuid, string email, string preferredUsername)
    {
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Email, email)], OpenIdConnectDefaults.AuthenticationScheme);
        if (encodedGuid != null)
        {
            identity.AddClaim(new Claim(CustomClaimTypes.ProvjudUserGuid, encodedGuid));
        }
        if (preferredUsername != null)
        {
            identity.AddClaim(new Claim(CustomClaimTypes.PreferredUsername, preferredUsername));
        }

        return new ClaimsPrincipal(identity);
    }

    [Fact]
    public void OpenIdConnectUsesTwentyMinutesForNonceAndCorrelation()
    {
        var options = GetOptions();
        var issuedAt = DateTimeOffset.UtcNow;
        var expectedExpiry = issuedAt.AddMinutes(20);
        var context = new DefaultHttpContext();

        Assert.Equal(TimeSpan.FromMinutes(20), options.ProtocolValidator.NonceLifetime);
        Assert.Equal(TimeSpan.FromMinutes(20), options.RemoteAuthenticationTimeout);
        Assert.Equal(expectedExpiry, options.NonceCookie.Build(context, issuedAt).Expires);
        Assert.Equal(expectedExpiry, options.CorrelationCookie.Build(context, issuedAt).Expires);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(17)]
    public void TokenResponseAcceptsMatchingNonceWithinWindow(int nonceAgeMinutes)
    {
        var nonce = CreateNonce(nonceAgeMinutes);
        GetOptions().ProtocolValidator.ValidateTokenResponse(CreateTokenResponse(nonce, nonce));
    }

    [Theory]
    [InlineData(21, "matching")]
    [InlineData(5, null)]
    [InlineData(5, "different")]
    public void TokenResponseRejectsExpiredMissingAndMismatchedNonce(int nonceAgeMinutes, string cookieNonce)
    {
        var nonce = CreateNonce(nonceAgeMinutes);
        var validationContext = CreateTokenResponse(nonce, cookieNonce == "matching" ? nonce : cookieNonce);

        Assert.Throws<OpenIdConnectProtocolInvalidNonceException>(() =>
            GetOptions().ProtocolValidator.ValidateTokenResponse(validationContext));
    }

    [Theory]
    [InlineData(false, false, "PCSS first", "PCSS last", "pcss@example.test")]
    [InlineData(false, true, "Stored first", "Stored last", "stored@example.test")]
    [InlineData(true, true, "Keycloak first", "Keycloak last", "keycloak@example.test")]
    public async Task PcssLoginPersistsLiveAuthorizationAndPreservesProfileDuringFallback(
        bool isNewUser, bool useFallback, string firstName, string lastName, string email)
    {
        using var login = new PcssLogin(isNewUser);
        if (useFallback)
        {
            await login.PrimeStaleList();
            login.FailUserList(HttpStatusCode.GatewayTimeout);
        }

        var context = await login.ValidateToken();

        Assert.Null(context.Result);
        var savedUser = Assert.IsType<UserDto>(login.SavedUser);
        Assert.Equal(firstName, savedUser.FirstName);
        Assert.Equal(lastName, savedUser.LastName);
        Assert.Equal(email, savedUser.Email);
        Assert.Equal("live-group", Assert.Single(savedUser.GroupIds));
        Assert.Equal("live-role-id", Assert.Single(savedUser.RoleIds));
        Assert.True(savedUser.IsActive);
        Assert.Equal(77, savedUser.JudgeId);
        Assert.Equal(PcssLogin.UserId, context.Principal.FindFirstValue(CustomClaimTypes.UserId));
        login.Client.Verify(client => client.GetUserAsync(PcssLogin.PcssUserId, CancellationToken.None), Times.Once);
        login.Users.Verify(users => users.AddAsync(It.IsAny<UserDto>()), isNewUser ? Times.Once() : Times.Never());
        login.Users.Verify(users => users.UpdateFromPcssAsync(It.IsAny<UserDto>()), isNewUser ? Times.Never() : Times.Once());
    }

    [Theory]
    [InlineData(false, "different-guid", PcssLogin.PcssUserId)]
    [InlineData(true, "different-guid", PcssLogin.PcssUserId)]
    [InlineData(false, PcssLogin.ProvjudGuid, 43)]
    public async Task PcssLoginRejectsContradictedFallbackIdentityBeforeWritingUser(bool isNewUser, string guid, int id)
    {
        using var login = new PcssLogin(isNewUser);
        await login.PrimeStaleList();
        login.FailUserList(HttpStatusCode.GatewayTimeout);
        login.Client.Setup(client => client.GetUserAsync(PcssLogin.PcssUserId, CancellationToken.None))
            .ReturnsAsync(new PcssUser { GUID = guid, UserId = id });

        var context = await login.ValidateToken();

        Assert.IsType<PcssFallbackIdentityMismatchException>(context.Result?.Failure);
        Assert.Null(context.Principal.FindFirstValue(CustomClaimTypes.UserId));
        Assert.Null(context.Principal.FindFirstValue(CustomClaimTypes.Permission));
        login.VerifyNoWrites();
    }

    [Theory]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    [InlineData(false, HttpStatusCode.GatewayTimeout)]
    [InlineData(true, HttpStatusCode.GatewayTimeout)]
    public async Task PcssLoginUsesStoredAuthorizationOnlyForExistingUsersWhenPcssIsUnavailable(
        bool isNewUser, HttpStatusCode statusCode)
    {
        using var login = new PcssLogin(isNewUser);
        login.FailUserList(statusCode);

        var context = await login.ValidateToken();

        if (isNewUser)
        {
            Assert.NotNull(context.Result?.Failure);
            Assert.Null(context.Principal.FindFirstValue(CustomClaimTypes.UserId));
        }
        else
        {
            Assert.Null(context.Result);
            Assert.Equal(PcssLogin.UserId, context.Principal.FindFirstValue(CustomClaimTypes.UserId));
            Assert.Equal("stored-permission", context.Principal.FindFirstValue(CustomClaimTypes.Permission));
        }

        login.VerifyNoWrites();
        login.Client.Verify(client => client.GetUserAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PcssLoginDoesNotTreatAbsenceFromAnExpiredListAsRevokedAccess()
    {
        using var login = new PcssLogin(isNewUser: false);
        login.Client.Setup(client => client.GetUsersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<PcssUser>());
        await login.PrimeStaleList();
        login.FailUserList(HttpStatusCode.GatewayTimeout);

        var context = await login.ValidateToken();

        Assert.Null(context.Result);
        Assert.Equal("stored-permission", context.Principal.FindFirstValue(CustomClaimTypes.Permission));
        login.VerifyNoWrites();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PcssLoginCanceledDuringSyncRejectsAuthenticationBeforeWritingUser(bool isNewUser)
    {
        using var login = new PcssLogin(isNewUser);
        using var cancellation = new CancellationTokenSource();
        var roles = new TaskCompletionSource<PcssUser>(TaskCreationOptions.RunContinuationsAsynchronously);
        login.Client.Setup(client => client.GetUserAsync(PcssLogin.PcssUserId, CancellationToken.None)).Returns(roles.Task);

        var validation = login.ValidateToken(cancellation.Token);
        login.Client.Verify(client => client.GetUserAsync(PcssLogin.PcssUserId, CancellationToken.None), Times.Once);
        cancellation.Cancel();
        roles.SetResult(PcssLogin.LiveUser());
        var context = await validation;

        Assert.IsAssignableFrom<OperationCanceledException>(context.Result?.Failure);
        Assert.Null(context.Principal.FindFirstValue(CustomClaimTypes.UserId));
        login.VerifyNoWrites();
    }

    [Fact]
    public async Task ProvincialCourtLoginCanceledDuringGuidRecoveryRejectsAuthenticationBeforeCreatingUser()
    {
        const string email = "new.user@provincialcourt.bc.ca";
        using var cancellation = new CancellationTokenSource();
        var userInfoHandler = new Mock<HttpMessageHandler>();
        userInfoHandler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() =>
            {
                cancellation.Cancel();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"sub":"test-user"}""", null, "application/json")
                };
            });
        using var userInfoClient = new HttpClient(userInfoHandler.Object);
        var users = new Mock<IUserService>();
        var sync = new Mock<IPcssSyncService>();
        using var services = CreateAuthenticationServices(CreateConfiguration())
            .AddSingleton(users.Object)
            .AddSingleton(sync.Object)
            .AddSingleton(Mock.Of<IHttpClientFactory>(factory => factory.CreateClient(nameof(OpenIdConnectEvents)) == userInfoClient))
            .BuildServiceProvider();
        var options = GetOptions(services);
        var httpContext = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellation.Token };
        var scheme = new AuthenticationScheme(OpenIdConnectDefaults.AuthenticationScheme, null, typeof(OpenIdConnectHandler));
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Email, email)], scheme.Name));
        var context = new TokenValidatedContext(httpContext, scheme, options, principal, new AuthenticationProperties())
        {
            TokenEndpointResponse = new OpenIdConnectMessage { AccessToken = "test-access-token" }
        };

        await options.Events.TokenValidated(context);

        Assert.IsAssignableFrom<OperationCanceledException>(context.Result?.Failure);
        Assert.Null(context.Principal.FindFirstValue(CustomClaimTypes.ProvjudUserGuid));
        Assert.Null(context.Principal.FindFirstValue(CustomClaimTypes.UserId));
        users.Verify(service => service.AddAsync(It.IsAny<UserDto>()), Times.Never);
    }

    [Fact]
    public async Task PcssLoginCanceledAfterTokenValidationDoesNotIssueSession()
    {
        using var login = new PcssLogin(isNewUser: false);
        using var cancellation = new CancellationTokenSource();
        var validation = await login.ValidateToken(cancellation.Token);
        Assert.Null(validation.Result);
        cancellation.Cancel();
        var ticket = new AuthenticationTicket(validation.Principal, validation.Properties, validation.Scheme.Name);
        var context = new TicketReceivedContext(validation.HttpContext, validation.Scheme, validation.Options, ticket);

        await validation.Options.Events.TicketReceived(context);

        Assert.True(context.Result?.Handled);
    }

    private static IConfiguration CreateConfiguration() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Keycloak:Authority"] = "https://identity.example.test",
            ["Keycloak:Client"] = "jasper-test",
            ["Keycloak:Secret"] = "test-secret",
            ["MONGODB_CONNECTION_STRING"] = "mongodb://example.test",
            ["Caching:UserExpiryMinutes"] = "2",
            ["Request:PartId"] = "1",
            ["Request:AgencyIdentifierId"] = "1",
            ["PCSS:JudgeId"] = "1",
            ["PCSS:JudgeHomeLocationId"] = "1"
        }).Build();

    private static ServiceCollection CreateAuthenticationServices(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddScvAuthentication(Mock.Of<IWebHostEnvironment>(), configuration);
        return services;
    }

    private static OpenIdConnectOptions GetOptions(IServiceProvider provider) =>
        provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);

    private static OpenIdConnectOptions GetOptions()
    {
        using var provider = CreateAuthenticationServices(CreateConfiguration()).BuildServiceProvider();
        return GetOptions(provider);
    }

    private static string CreateNonce(int ageMinutes) =>
        DateTime.UtcNow.AddMinutes(-ageMinutes).ToBinary().ToString(CultureInfo.InvariantCulture) + ".test-value";

    private static OpenIdConnectProtocolValidationContext CreateTokenResponse(string nonce, string cookieNonce)
    {
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken("https://identity.example.test", "jasper-test",
        [
            new Claim(JwtRegisteredClaimNames.Sub, "test-user"),
            new Claim(JwtRegisteredClaimNames.Iat, EpochTime.GetIntDate(now).ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new Claim(JwtRegisteredClaimNames.Nonce, nonce)
        ], now.AddMinutes(-1), now.AddMinutes(10));

        return new OpenIdConnectProtocolValidationContext
        {
            ClientId = "jasper-test",
            Nonce = cookieNonce,
            ProtocolMessage = new OpenIdConnectMessage { IdToken = "id-token", AccessToken = "access-token" },
            ValidatedIdToken = token
        };
    }

    private sealed class PcssLogin : IDisposable
    {
        public const string UserId = "jasper-user";
        public const string ProvjudGuid = "01000000000000000000000000000000";
        public const int PcssUserId = 42;
        private const string LiveRole = "live-role";
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private readonly ServiceProvider _services;
        private readonly PcssAuthorizationService _authorization;
        private readonly PcssLoginTimeProvider _time = new();

        public Mock<IUserService> Users { get; } = new();
        public Mock<IAuthorizationServicesClient> Client { get; } = new();
        public UserDto SavedUser { get; private set; }

        public PcssLogin(bool isNewUser)
        {
            var storedUser = isNewUser ? null : new UserDto
            {
                Id = UserId, NativeGuid = ProvjudGuid, FirstName = "Stored first", LastName = "Stored last",
                Email = "stored@example.test", IsActive = true, Roles = ["Stored role"], Permissions = ["stored-permission"]
            };
            Users.Setup(users => users.GetForPcssSyncAsync(ProvjudGuid, "keycloak@example.test")).ReturnsAsync(storedUser);
            Users.Setup(users => users.AddAsync(It.IsAny<UserDto>())).ReturnsAsync((UserDto user) => Save(user));
            Users.Setup(users => users.UpdateFromPcssAsync(It.IsAny<UserDto>())).ReturnsAsync((UserDto user) =>
            {
                Save(user);
                return OperationResult.Success();
            });
            Users.Setup(users => users.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(() => SavedUser ?? storedUser);

            Client.Setup(client => client.GetUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[]
            {
                new PcssUser
                {
                    GUID = ProvjudGuid, UserId = PcssUserId, GivenName = "PCSS first", Surname = "PCSS last",
                    Email = "pcss@example.test", Roles = [new EffectiveRoleItem { Name = "cached-role", EffectiveDate = "2000-01-01" }]
                }
            });
            Client.Setup(client => client.GetUserAsync(PcssUserId, CancellationToken.None)).ReturnsAsync(LiveUser());

            var groups = new Mock<IGroupService>();
            groups.Setup(service => service.GetGroupsByAliases(It.Is<IEnumerable<string>>(names => names.SequenceEqual(new[] { LiveRole }))))
                .ReturnsAsync(OperationResult<IEnumerable<GroupDto>>.Success([new GroupDto { Id = "live-group" }]));
            var roles = new Mock<IRoleService>();
            roles.Setup(service => service.GetRolesByAliases(It.Is<IEnumerable<string>>(names => names.SequenceEqual(new[] { LiveRole }))))
                .ReturnsAsync(OperationResult<IEnumerable<RoleDto>>.Success([new RoleDto { Id = "live-role-id" }]));
            var judges = new Mock<IJudgeService>();
            judges.Setup(service => service.GetJudges(null, null))
                .ReturnsAsync(new[] { new PersonSearchItem { PersonId = 77, UserId = PcssUserId, HomeLocationId = 4 } });

            var configuration = CreateConfiguration();
            var cache = new CachingService(new MemoryCacheProvider(_cache));
            _authorization = new PcssAuthorizationService(configuration, Client.Object, cache,
                NullLogger<PcssAuthorizationService>.Instance, timeProvider: _time);
            var sync = new PcssSyncService(_authorization, groups.Object, judges.Object, Mock.Of<IRepositoryBase<Group>>(),
                Mock.Of<IRepositoryBase<Role>>(), roles.Object, NullLogger<PcssSyncService>.Instance);
            _services = CreateAuthenticationServices(configuration)
                .AddSingleton<IUserService>(Users.Object)
                .AddSingleton<IPcssSyncService>(sync)
                .AddSingleton<IJudgeService>(judges.Object)
                .BuildServiceProvider();
        }

        public async Task PrimeStaleList()
        {
            await _authorization.RefreshUsers();
            _time.UtcNow += TimeSpan.FromMinutes(2);
        }

        public void FailUserList(HttpStatusCode statusCode) =>
            Client.Setup(client => client.GetUsersAsync(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new ApiException("PCSS returned an error.", (int)statusCode, null,
                    new Dictionary<string, IEnumerable<string>>(), null));

        public async Task<TokenValidatedContext> ValidateToken(CancellationToken cancellationToken = default)
        {
            var httpContext = new DefaultHttpContext { RequestServices = _services, RequestAborted = cancellationToken };
            var scheme = new AuthenticationScheme(OpenIdConnectDefaults.AuthenticationScheme, null, typeof(OpenIdConnectHandler));
            var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(CustomClaimTypes.ProvjudUserGuid, Convert.ToBase64String(Convert.FromHexString(ProvjudGuid))),
                new Claim(ClaimTypes.GivenName, "Keycloak first"),
                new Claim(ClaimTypes.Surname, "Keycloak last"),
                new Claim(ClaimTypes.Email, "keycloak@example.test")
            ], scheme.Name));
            var options = GetOptions(_services);
            var context = new TokenValidatedContext(httpContext, scheme, options, principal, new AuthenticationProperties());
            await options.Events.TokenValidated(context);
            return context;
        }

        public static PcssUser LiveUser() => new()
        {
            GUID = ProvjudGuid, UserId = PcssUserId,
            Roles = [new EffectiveRoleItem { Name = LiveRole, EffectiveDate = "2000-01-01" }]
        };

        public void VerifyNoWrites()
        {
            Users.Verify(users => users.AddAsync(It.IsAny<UserDto>()), Times.Never);
            Users.Verify(users => users.UpdateFromPcssAsync(It.IsAny<UserDto>()), Times.Never);
        }

        private OperationResult<UserDto> Save(UserDto user)
        {
            user.Id = UserId;
            SavedUser = user;
            return OperationResult<UserDto>.Success(user);
        }

        public void Dispose()
        {
            _services.Dispose();
            _cache.Dispose();
        }
    }

    private sealed class PcssLoginTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
