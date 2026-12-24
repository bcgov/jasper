using System.Collections.Generic;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Scv.Api.Controllers;
using Scv.Api.Infrastructure.Authorization;
using Scv.Api.Services;
using Scv.Core.Helpers;
using Scv.Core.Infrastructure.Authorization;
using Scv.Db.Models;
using Scv.Models;
using Xunit;

namespace tests.api.Controllers;

public class OrderTermTemplatesControllerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetOrderTermTemplates_ReturnsServiceResult(bool empty)
    {
        IReadOnlyList<OrderTermTemplateDto> templates = empty
            ? []
            : [new() { Id = "term-1", TermCode = "D01", TermPart = "Part", TermTopic = "Topic", TermTitle = "Title", TermText = "<div>Term</div>" }];
        using var request = new CancellationTokenSource();
        var service = new Mock<IOrderTermTemplateService>(MockBehavior.Strict);
        service.Setup(s => s.GetAvailableTemplatesAsync(request.Token)).ReturnsAsync(templates);
        var controller = new OrderTermTemplatesController(service.Object);

        var result = await controller.GetOrderTermTemplates(request.Token);

        Assert.Same(templates, Assert.IsType<OkObjectResult>(result.Result).Value);
        service.Verify(s => s.GetAvailableTemplatesAsync(request.Token), Times.Once);
    }

    [Theory]
    [InlineData(Permission.USE_FAMILY_DESK_ORDER_EDITOR, true)]
    [InlineData(Permission.USE_ENHANCED_COURT_LOCATION, false)]
    public async Task PermissionFilter_RequiresFamilyDeskOrderEditorPermission(string permission, bool authorized)
    {
        var endpoint = typeof(OrderTermTemplatesController).GetMethod(nameof(OrderTermTemplatesController.GetOrderTermTemplates));
        var attribute = Assert.IsType<RequiresPermissionAttribute>(endpoint.GetCustomAttribute<RequiresPermissionAttribute>());
        using var services = new ServiceCollection()
            .AddLogging()
            .AddHttpContextAccessor()
            .AddAuthorization()
            .AddTransient<IAuthorizationHandler, PermissionHandler>()
            .BuildServiceProvider();
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(CustomClaimTypes.Permission, permission), new Claim(CustomClaimTypes.IsActive, "true")],
                "TestAuthType"))
        };
        services.GetRequiredService<IHttpContextAccessor>().HttpContext = httpContext;
        var actionContext = new ActionContext(httpContext, new RouteData(), new ControllerActionDescriptor());
        var filterContext = new AuthorizationFilterContext(actionContext, []);
        var filter = Assert.IsAssignableFrom<IAsyncAuthorizationFilter>(attribute.CreateInstance(services));

        await filter.OnAuthorizationAsync(filterContext);

        if (authorized)
        {
            Assert.Null(filterContext.Result);
        }
        else
        {
            Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(filterContext.Result).StatusCode);
        }
    }
}
