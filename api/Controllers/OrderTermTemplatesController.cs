using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Scv.Api.Infrastructure.Authorization;
using Scv.Api.Services;
using Scv.Db.Models;
using Scv.Models;

namespace Scv.Api.Controllers;

[Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
[Route("api/order-term-templates")]
[ApiController]
public class OrderTermTemplatesController(IOrderTermTemplateService service) : ControllerBase
{
    /// <summary>Returns the templates available on the current BC business date in natural term-code order.</summary>
    [HttpGet]
    [RequiresPermission(permissions: Permission.USE_FAMILY_DESK_ORDER_EDITOR)]
    [ProducesResponseType(typeof(IReadOnlyList<OrderTermTemplateDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<OrderTermTemplateDto>>> GetOrderTermTemplates(CancellationToken cancellationToken)
    {
        var templates = await service.GetAvailableTemplatesAsync(cancellationToken);
        return Ok(templates);
    }
}
