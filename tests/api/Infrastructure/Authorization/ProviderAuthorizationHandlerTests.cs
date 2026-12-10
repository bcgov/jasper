using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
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

    [Theory]
    [InlineData(typeof(UsersController), nameof(UsersController.RequestAccess), false, true)]
    [InlineData(typeof(UsersController), nameof(UsersController.RequestAccess), true, true)]
    [InlineData(typeof(UsersController), nameof(UsersController.GetMyUser), false, false)]
    [InlineData(typeof(UsersController), nameof(UsersController.GetMyUser), true, false)]
    [InlineData(typeof(AuthController), nameof(AuthController.UserInfo), false, false)]
    [InlineData(typeof(AuthController), nameof(AuthController.UserInfo), true, false)]
    [InlineData(typeof(ApplicationController), nameof(ApplicationController.GetApplicationInfo), false, false)]
    public async Task HandleAsync_OnlyLetsRequestAccessContinueWithStaleClaims(
        Type controller, string actionName, bool isPcss, bool expectedSuccess)
    {
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId))
            .ReturnsAsync(new UserDto { Id = UserId, IsActive = true, Groups = ["Judiciary"], Roles = ["Judge"] });

        var principal = CreateFederatedUser(new UserDto { Id = UserId }, isPcss: isPcss);
        var httpContext = CreateEndpointContext(controller, actionName, principal);
        var policy = new AuthorizationPolicyBuilder()
            .AddRequirements(new ProviderAuthorizationHandler.ProviderRequirement()).Build();
        var context = new AuthorizationHandlerContext(policy.Requirements, principal, httpContext);

        await new ProviderAuthorizationHandler(userService.Object).HandleAsync(context);

        Assert.Equal(expectedSuccess, context.HasSucceeded);
        if (!expectedSuccess)
        {
            Assert.Equal("User claims changed since last authentication.", Assert.Single(context.FailureReasons).Message);
            var result = PolicyAuthorizationResult.Forbid(AuthorizationFailure.Failed(context.FailureReasons));
            await new AuthorizationRedirectMiddlewareResultHandler().HandleAsync(
                _ => throw new InvalidOperationException("Stale claims must stop the request."), httpContext, policy, result);
            Assert.Equal(StatusCodes.Status409Conflict, httpContext.Response.StatusCode);
        }
    }

    [Theory]
    [InlineData(typeof(AuthController), nameof(AuthController.UserInfo), true, true, true)]
    [InlineData(typeof(AuthController), nameof(AuthController.UserInfo), false, true, true)]
    [InlineData(typeof(UsersController), nameof(UsersController.GetMyUser), true, true, true)]
    [InlineData(typeof(UsersController), nameof(UsersController.GetMyUser), false, true, true)]
    [InlineData(typeof(UsersController), nameof(UsersController.RequestAccess), true, true, true)]
    [InlineData(typeof(UsersController), nameof(UsersController.RequestAccess), false, true, true)]
    [InlineData(typeof(ApplicationController), nameof(ApplicationController.GetApplicationInfo), true, true, false)]
    [InlineData(typeof(ApplicationController), nameof(ApplicationController.GetApplicationInfo), false, true, false)]
    [InlineData(typeof(UsersController), nameof(UsersController.GetAll), false, true, false)]
    [InlineData(typeof(UsersController), nameof(UsersController.MarkReleaseNotesViewed), true, true, false)]
    [InlineData(typeof(AuthController), nameof(AuthController.UserInfo), true, false, false)]
    [InlineData(typeof(UsersController), nameof(UsersController.GetMyUser), true, false, false)]
    [InlineData(typeof(UsersController), nameof(UsersController.RequestAccess), false, false, false)]
    public async Task ProviderPolicy_OnlyAllowsSessionInformationAndAccessRequestsForUnapprovedUsers(
        Type controller, string actionName, bool isPcss, bool authenticated, bool expectedSuccess)
    {
        var userService = new Mock<IUserService>();
        var user = new UserDto { Id = UserId };
        userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(user);
        var principal = CreateFederatedUser(user, isPcss: isPcss, authenticated: authenticated);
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
        if (!expectedSuccess)
        {
            Assert.Empty(result.Failure.FailureReasons);
        }
    }

    [Theory]
    [InlineData(true, true, true, true, null, true, true)]
    [InlineData(false, true, true, true, null, true, true)]
    [InlineData(false, true, true, true, null, false, false)]
    [InlineData(true, false, true, true, "judiciary", true, false)]
    [InlineData(false, false, true, true, "judiciary", true, false)]
    [InlineData(false, true, false, true, "court-viewer-supreme", true, false)]
    [InlineData(true, true, false, true, "court-viewer-provincial", true, false)]
    [InlineData(false, true, true, false, "court-viewer-provincial", true, false)]
    [InlineData(true, true, true, false, "judiciary", true, false)]
    public async Task HandleAsync_UsesResolvedDatabaseAuthorizationForGeneralAccess(
        bool isPcss, bool isActive, bool hasGroups, bool hasRoles, string keycloakGroup, bool authenticated, bool expectedSuccess)
    {
        var user = new UserDto
        {
            Id = UserId,
            IsActive = isActive,
            GroupIds = ["stored-group-id"],
            Groups = hasGroups ? ["Judiciary"] : [],
            Roles = hasRoles ? ["Judge"] : []
        };
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(user);
        var principal = CreateFederatedUser(user, isPcss, authenticated, keycloakGroup);
        var httpContext = CreateEndpointContext(typeof(ApplicationController), nameof(ApplicationController.GetApplicationInfo), principal);
        var context = new AuthorizationHandlerContext([new ProviderAuthorizationHandler.ProviderRequirement()], principal, httpContext);

        await new ProviderAuthorizationHandler(userService.Object).HandleAsync(context);

        Assert.Equal(expectedSuccess, context.HasSucceeded);
        Assert.Empty(context.FailureReasons);
        userService.Verify(s => s.GetByIdWithPermissionsAsync(UserId), authenticated ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData(typeof(ApplicationController), nameof(ApplicationController.GetApplicationInfo), false)]
    [InlineData(typeof(ApplicationController), nameof(ApplicationController.GetApplicationInfo), true)]
    [InlineData(typeof(AuthController), nameof(AuthController.UserInfo), false)]
    [InlineData(typeof(AuthController), nameof(AuthController.UserInfo), true)]
    public async Task HandleAsync_DeniesAccessWithoutAnExistingDatabaseUser(Type controller, string actionName, bool hasUserId)
    {
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync((UserDto)null);
        var user = hasUserId ? new UserDto { Id = UserId } : null;
        var principal = CreateFederatedUser(user, keycloakGroup: "court-viewer-supreme");
        var httpContext = CreateEndpointContext(controller, actionName, principal);
        var context = new AuthorizationHandlerContext([new ProviderAuthorizationHandler.ProviderRequirement()], principal, httpContext);

        await new ProviderAuthorizationHandler(userService.Object).HandleAsync(context);

        Assert.False(context.HasSucceeded);
        if (hasUserId)
        {
            Assert.Equal("User claims changed since last authentication.", Assert.Single(context.FailureReasons).Message);
        }
        else
        {
            Assert.Empty(context.FailureReasons);
        }
        userService.Verify(s => s.GetByIdWithPermissionsAsync(It.IsAny<string>()), hasUserId ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData(typeof(ApplicationController), nameof(ApplicationController.GetApplicationInfo))]
    [InlineData(typeof(AuthController), nameof(AuthController.UserInfo))]
    [InlineData(typeof(UsersController), nameof(UsersController.GetMyUser))]
    [InlineData(typeof(UsersController), nameof(UsersController.RequestAccess))]
    [InlineData(typeof(FilesController), nameof(FilesController.GetCivilFileDetailByFileId))]
    [InlineData(typeof(FilesController), nameof(FilesController.GetCivilCourtSummaryReport))]
    [InlineData(typeof(FilesController), nameof(FilesController.GetDocument))]
    [InlineData(typeof(FilesController), nameof(FilesController.GetArchive))]
    public async Task HandleAsync_ExplicitlyDeniesVcUsersEvenWithDatabaseAuthorization(Type controller, string actionName)
    {
        var user = new UserDto { Id = UserId, IsActive = true, Groups = ["Judiciary"], Roles = ["Judge"] };
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetByIdWithPermissionsAsync(UserId)).ReturnsAsync(user);
        var principal = CreateFederatedUser(user, keycloakGroup: "court-viewer-supreme", preferredUsername: "user@vc");
        var httpContext = CreateEndpointContext(controller, actionName, principal);
        var context = new AuthorizationHandlerContext([new ProviderAuthorizationHandler.ProviderRequirement()], principal, httpContext);

        await new ProviderAuthorizationHandler(userService.Object).HandleAsync(context);

        Assert.False(context.HasSucceeded);
        Assert.True(context.HasFailed);
        Assert.Empty(context.FailureReasons);
        userService.Verify(s => s.GetByIdWithPermissionsAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task HandleAsync_RetainsSiteMinderAuthorization()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([], SiteMinderAuthenticationHandler.SiteMinder));
        var httpContext = CreateEndpointContext(typeof(ApplicationController), nameof(ApplicationController.GetApplicationInfo), principal);
        var authContext = new AuthorizationHandlerContext([new ProviderAuthorizationHandler.ProviderRequirement()], principal, httpContext);

        await new ProviderAuthorizationHandler(Mock.Of<IUserService>()).HandleAsync(authContext);

        Assert.True(authContext.HasSucceeded);
    }

    private static ClaimsPrincipal CreateFederatedUser(UserDto user, bool isPcss = false, bool authenticated = true,
        string keycloakGroup = null, string preferredUsername = null)
    {
        var claims = new List<Claim> { new(CustomClaimTypes.IsActive, (user?.IsActive == true).ToString()) };
        if (user != null)
        {
            claims.Add(new Claim(CustomClaimTypes.UserId, user.Id));
            foreach (var role in user.Roles)
            {
                claims.Add(new Claim(CustomClaimTypes.Role, role));
            }
        }
        if (isPcss)
        {
            claims.Add(new Claim(CustomClaimTypes.ProvjudUserGuid, EncodedGuid));
        }
        claims.Add(new Claim(CustomClaimTypes.PreferredUsername, preferredUsername ?? (isPcss ? "user@provjud" : "user@idir")));
        if (keycloakGroup != null)
        {
            claims.Add(new Claim(CustomClaimTypes.Groups, keycloakGroup));
        }
        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticated ? TokenValidationParameters.DefaultAuthenticationType : null));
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
}
