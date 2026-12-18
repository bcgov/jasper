using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.IdentityModel.Tokens;
using Scv.Api.Controllers;
using Scv.Api.Infrastructure.Authentication;
using Scv.Api.Services;
using Scv.Core.Helpers.Extensions;
using Scv.Models.AccessControlManagement;
using static Scv.Api.Infrastructure.Authorization.ProviderAuthorizationHandler;

namespace Scv.Api.Infrastructure.Authorization
{
    public class ProviderAuthorizationHandler(IUserService userService) : AuthorizationHandler<ProviderRequirement>, IAuthorizationRequirement
    {
        private readonly IUserService _userService = userService;

        public sealed class ProviderRequirement : IAuthorizationRequirement
        {
            public ProviderRequirement() { }
        }

        /// <summary>
        /// Authorizes SiteMinder and federated JASPER users under the provider policy.
        /// </summary>
        protected async override Task HandleRequirementAsync(AuthorizationHandlerContext context, ProviderRequirement requirement)
        {
            var user = context.User;
            if (user.Identity?.IsAuthenticated != true)
            {
                return;
            }

            if (user.IsVcUser())
            {
                // A failure reason from this handler triggers stale-session recovery.
                context.Fail();
                return;
            }

            var authenticationType = user.Identity.AuthenticationType;
            var isSiteMinder = authenticationType == SiteMinderAuthenticationHandler.SiteMinder;
            if (!isSiteMinder && authenticationType != TokenValidationParameters.DefaultAuthenticationType)
            {
                return;
            }

            var actionDescriptor = (context.Resource as HttpContext)?.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
            var isUserController = actionDescriptor?.ControllerTypeInfo?.AsType() == typeof(UsersController);
            var isRequestAccess = isUserController && actionDescriptor.ActionName == nameof(UsersController.RequestAccess);
            var isGetMyUser = isUserController && actionDescriptor.ActionName == nameof(UsersController.GetMyUser);
            var isAuthInfo = actionDescriptor?.ControllerTypeInfo?.AsType() == typeof(AuthController)
                && actionDescriptor.ActionName == nameof(AuthController.UserInfo);

            var userId = user.UserId();
            UserDto databaseUser = null;
            if (!string.IsNullOrWhiteSpace(userId))
            {
                databaseUser = await _userService.GetByIdWithPermissionsAsync(userId);
                if (databaseUser == null || (!isRequestAccess && user.HasChanged(databaseUser)))
                {
                    context.Fail(new AuthorizationFailureReason(this, "User claims changed since last authentication."));
                    return;
                }
            }

            if (isSiteMinder || isRequestAccess || isGetMyUser
                || (databaseUser != null && (isAuthInfo || databaseUser.HasJasperAccess())))
            {
                context.Succeed(requirement);
            }
        }
    }
}
