using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Scv.Api.Infrastructure.Authorization;
using Scv.Api.Models;
using Scv.Api.Services;
using Scv.Models.Lookup;
using Scv.Models.Order;

namespace Scv.Api.Controllers
{
    [Authorize(AuthenticationSchemes = "SiteMinder, OpenIdConnect", Policy = nameof(ProviderAuthorizationHandler))]
    [Route("api/[controller]")]
    [ApiController]
    public class CodesController(LookupService lookupService) : ControllerBase
    {
        private readonly LookupService _lookupService = lookupService;

        /// <summary>
        /// Gets the Court Classes
        /// </summary>
        /// <returns>Court Classes Lookup</returns>
        [HttpGet]
        [Route("court/classes")]
        public async Task<ActionResult<List<LookupCode>>> GetCourtClasses()
        {
            var classes = await _lookupService.GetCourtClass();

            var classesList = classes.Select(level => new LookupCode
            {
                LongDesc = level.LongDesc,
                ShortDesc = level.ShortDesc,
                Code = level.Code
            }).ToList();

            return Ok(classesList);
        }

        /// <summary>
        /// Gets External Role information
        /// </summary>
        /// <returns>External Role Lookups</returns>
        [HttpGet]
        [Route("roles")]
        public async Task<ActionResult<List<LookupCode>>> GetRoles()
        {
            var roles = await _lookupService.GetRoles();

            var rolesList = roles.Select(level => new LookupCode
            {
                LongDesc = level.LongDesc,
                ShortDesc = level.ShortDesc,
                Code = level.Code
            });

            return Ok(rolesList);
        }

        [HttpGet]
        [Route("orders/types")]
        public ActionResult<List<LookupCode>> GetOrderTypes() =>
            Ok(CourtListTypeDescriptor.ReportingTypes.Select(type => ToLookupCode(type.Code, type.Description)).ToList());

        [HttpGet]
        [Route("orders/priorities")]
        public ActionResult<List<LookupCode>> GetOrderPriorities() =>
            Ok(OrderSearchRequest.PriorityCodes.Select(code => ToLookupCode(code,
                code == OrderSearchRequest.NoPriority ? "No Priority" : PriorityTypeDescriptor.Describe(code))).ToList());

        [HttpGet]
        [Route("orders/statuses")]
        public ActionResult<List<LookupCode>> GetOrderStatuses() => Ok(GetOrderStatusCodes<OrderStatus>());

        [HttpGet]
        [Route("orders/submit-statuses")]
        public ActionResult<List<LookupCode>> GetOrderSubmitStatuses() => Ok(GetOrderStatusCodes<SubmitStatus>());

        private static List<LookupCode> GetOrderStatusCodes<TStatus>() where TStatus : struct, Enum =>
            Enum.GetNames<TStatus>().Select(code => ToLookupCode(code, OrderReportingDescriptions.DescribeStatus(code))).ToList();

        private static LookupCode ToLookupCode(string code, string description) => new()
        {
            Code = code,
            ShortDesc = description,
            LongDesc = description
        };
    }
}
