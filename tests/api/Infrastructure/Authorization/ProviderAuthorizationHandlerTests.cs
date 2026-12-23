using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Scv.Api.Controllers;
using Scv.Api.Infrastructure.Authorization;
using Scv.Api.Infrastructure.Authentication;
using Scv.Api.Infrastructure.Options;
using Scv.Api.Services;
using Scv.Core.Helpers;
using Scv.Models.AccessControlManagement;
using Xunit;

namespace tests.api.Infrastructure.Authorization;

public class ProviderAuthorizationHandlerTests
{
    private const string UserId = "user-id";
    private const string EncodedGuid = "AQAAAAAAAAAAAAAAAAAAAA==";
    private const string TraceIdentifier = "request-trace";

    [Theory]
    [InlineData(typeof(UsersController), nameof(UsersController.RequestAccess), true)]
    [InlineData(typeof(UsersController), nameof(UsersController.GetMyUser), false)]
    [InlineData(typeof(AuthController), nameof(AuthController.UserInfo), false)]
    public async Task HandleAsync_OnlyLetsRequestAccessContinueWithStaleClaims(Type controller, string actionName, bool expectedSuccess)
    {
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId))
            .ReturnsAsync(new UserDto { Id = UserId, IsActive = true, Roles = ["Judge"] });

        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(CustomClaimTypes.UserId, UserId),
            new Claim(CustomClaimTypes.ProvjudUserGuid, EncodedGuid)
        ], "TestAuthType"));
        var httpContext = CreateEndpointContext(controller, actionName, principal);
        var context = new AuthorizationHandlerContext([new ProviderAuthorizationHandler.ProviderRequirement()], principal, httpContext);

        await new ProviderAuthorizationHandler(userService.Object, NullLogger<ProviderAuthorizationHandler>.Instance).HandleAsync(context);

        Assert.Equal(expectedSuccess, context.HasSucceeded);
        if (!expectedSuccess)
        {
            Assert.Equal("User claims changed since last authentication.", Assert.Single(context.FailureReasons).Message);
        }
    }

    [Theory]
    [InlineData(typeof(AuthController), nameof(AuthController.UserInfo), true, false, false, true)]
    [InlineData(typeof(UsersController), nameof(UsersController.GetMyUser), true, false, false, true)]
    [InlineData(typeof(ApplicationController), nameof(ApplicationController.GetApplicationInfo), true, false, false, false)]
    [InlineData(typeof(ApplicationController), nameof(ApplicationController.GetApplicationInfo), true, true, false, false)]
    [InlineData(typeof(ApplicationController), nameof(ApplicationController.GetApplicationInfo), true, false, true, true)]
    [InlineData(typeof(AuthController), nameof(AuthController.UserInfo), false, false, false, false)]
    [InlineData(typeof(UsersController), nameof(UsersController.GetMyUser), false, false, false, false)]
    public async Task ProviderPolicy_OnlyAllowsSelfInformationWithoutPcssAccess(Type controller, string actionName,
        bool authenticated, bool hasIdentityProviderGroup, bool hasJasperAccess, bool expectedSuccess)
    {
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(new UserDto
        {
            Id = UserId,
            IsActive = hasJasperAccess,
            GroupIds = hasJasperAccess ? ["judiciary"] : [],
            Roles = hasJasperAccess ? ["Judge"] : []
        });
        var claims = new List<Claim>
        {
            new(CustomClaimTypes.UserId, UserId),
            new(CustomClaimTypes.ProvjudUserGuid, EncodedGuid),
            new(CustomClaimTypes.IsActive, hasJasperAccess.ToString())
        };
        if (hasJasperAccess)
        {
            claims.Add(new Claim(CustomClaimTypes.Role, "Judge"));
        }
        if (hasIdentityProviderGroup)
        {
            claims.Add(new Claim(CustomClaimTypes.Groups, "court-viewer-provincial"));
        }
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticated ? TokenValidationParameters.DefaultAuthenticationType : null));
        var httpContext = CreateEndpointContext(controller, actionName, principal);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton(userService.Object);
        services.AddSingleton(Options.Create(new KeycloakOptions { Authority = "https://identity.example.com" }));
        services.AddScvAuthorization();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();

        var result = await authorization.AuthorizeAsync(principal, httpContext, nameof(ProviderAuthorizationHandler));

        Assert.Equal(expectedSuccess, result.Succeeded);
    }

    [Fact]
    public async Task HandleAsync_RetainsSiteMinderAuthorization()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([], SiteMinderAuthenticationHandler.SiteMinder));
        var httpContext = CreateEndpointContext(typeof(CasesController), nameof(CasesController.GetAssignedCases), principal);
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Path = "/api/cases";
        var authContext = new AuthorizationHandlerContext([new ProviderAuthorizationHandler.ProviderRequirement()], principal, httpContext);
        var userService = new Mock<IUserService>();
        var logger = new RecordingLogger();

        await new ProviderAuthorizationHandler(userService.Object, logger).HandleAsync(authContext);

        authContext.HasSucceeded.Should().BeTrue("the SiteMinder principal did not require a persisted user lookup");
        userService.Verify(s => s.GetByIdWithPermissionsAsync(It.IsAny<string>()), Times.Never);
        logger.Entries.Should().BeEmpty();
    }

    [Theory]
    [InlineData("GET", "/api/courtlist", true)]
    [InlineData("GET", "/api/location", true)]
    [InlineData("GET", "/api/dashboard/today", true)]
    [InlineData("GET", "/api/dashboard/my-schedule", true)]
    [InlineData("GET", "/api/cases", true)]
    [InlineData("GET", "/API/Cases", true)]
    [InlineData("POST", "/api/courtlist", false)]
    [InlineData("GET", "/api/courtlist/generate-report", false)]
    [InlineData("GET", "/api/users", false)]
    [InlineData("GET", null, false)]
    public async Task HandleAsync_LogsOnlyTargetRequestsWithoutChangingAuthorization(string method, string path, bool shouldLog)
    {
        var logger = new RecordingLogger();
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId))
            .Callback(() => logger.Entries.Should().HaveCount(shouldLog ? 1 : 0))
            .ReturnsAsync(new UserDto { Id = UserId });
        var context = CreateDiagnosticContext(method, path);

        await new ProviderAuthorizationHandler(userService.Object, logger).HandleAsync(context);

        context.HasSucceeded.Should().BeTrue("the persisted user matches the SiteMinder principal");
        userService.Verify(s => s.GetByIdWithPermissionsAsync(UserId), Times.Once);
        if (shouldLog)
        {
            AssertLookupDiagnostics(logger, path, "Completed");
        }
        else
        {
            logger.Entries.Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandleAsync_LogsExceptionalCompletionAndPropagatesIt(bool cancelled)
    {
        const string path = "/api/cases";
        var logger = new RecordingLogger();
        var userService = new Mock<IUserService>();
        var pendingLookup = new TaskCompletionSource<UserDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).Returns(pendingLookup.Task);
        var handler = new ProviderAuthorizationHandler(userService.Object, logger);

        var authorization = handler.HandleAsync(CreateDiagnosticContext(HttpMethods.Get, path));

        logger.Entries.Should().ContainSingle("the lookup is still pending");
        Func<Task> act = () => authorization;
        if (cancelled)
        {
            var token = new CancellationToken(canceled: true);
            pendingLookup.SetCanceled(token);
            var failure = await act.Should().ThrowAsync<OperationCanceledException>();
            failure.Which.CancellationToken.Should().Be(token);
            authorization.Status.Should().Be(TaskStatus.Canceled);
        }
        else
        {
            var exception = new TimeoutException("Lookup failed");
            pendingLookup.SetException(exception);
            var failure = await act.Should().ThrowAsync<TimeoutException>();
            failure.Which.Should().BeSameAs(exception);
        }

        userService.Verify(s => s.GetByIdWithPermissionsAsync(UserId), Times.Once);
        AssertLookupDiagnostics(logger, path, "Exceptional");
    }

    private static AuthorizationHandlerContext CreateDiagnosticContext(string method, string path)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(CustomClaimTypes.UserId, UserId)], SiteMinderAuthenticationHandler.SiteMinder));
        DefaultHttpContext httpContext = null;
        if (path != null)
        {
            httpContext = new DefaultHttpContext { User = principal, TraceIdentifier = TraceIdentifier };
            httpContext.Request.Method = method;
            httpContext.Request.Path = path;
            httpContext.Request.QueryString = new QueryString("?sample=not-logged");
        }

        return new AuthorizationHandlerContext([new ProviderAuthorizationHandler.ProviderRequirement()], principal, httpContext);
    }

    private static void AssertLookupDiagnostics(RecordingLogger logger, string path, string outcome)
    {
        logger.Entries.Should().SatisfyRespectively(
            started => started.Fields.Should().HaveCount(3).And
                .Contain("{OriginalFormat}", "504 Diagnostic: Authorization user lookup started {Path} {TraceIdentifier}")
                .And.Contain("Path", path).And.Contain("TraceIdentifier", TraceIdentifier),
            finished =>
            {
                finished.Fields.Should().HaveCount(5).And
                    .Contain("{OriginalFormat}", "504 Diagnostic: Authorization user lookup finished {Path} {TraceIdentifier} {ElapsedMilliseconds} ms {Outcome}")
                    .And.Contain("Path", path).And.Contain("TraceIdentifier", TraceIdentifier).And.Contain("Outcome", outcome);
                finished.Fields.Should().ContainKey("ElapsedMilliseconds").WhoseValue.Should()
                    .BeOfType<long>().Which.Should().BeGreaterThanOrEqualTo(0);
            });
        logger.Entries.Should().AllSatisfy(entry =>
        {
            entry.Level.Should().Be(LogLevel.Debug);
            entry.Exception.Should().BeNull();
        });
    }

    private static DefaultHttpContext CreateEndpointContext(Type controller, string actionName, ClaimsPrincipal principal)
    {
        var httpContext = new DefaultHttpContext { User = principal };
        httpContext.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new ControllerActionDescriptor
        {
            ControllerTypeInfo = controller.GetTypeInfo(),
            ActionName = actionName
        }), actionName));
        return httpContext;
    }

    private sealed class RecordingLogger : ILogger<ProviderAuthorizationHandler>
    {
        public List<(LogLevel Level, Dictionary<string, object> Fields, Exception Exception)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Debug;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            => Entries.Add((logLevel, ((IReadOnlyList<KeyValuePair<string, object>>)state)
                .ToDictionary(field => field.Key, field => field.Value), exception));
    }
}
