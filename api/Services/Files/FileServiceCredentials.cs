using System;
using System.Security.Claims;
using Scv.Core.Helpers.Extensions;

namespace Scv.Api.Services.Files;

internal static class FileServiceCredentials
{
    internal static void RequireUserCredentials(ClaimsPrincipal user)
    {
        var requestAgencyIdentifierId = user.AgencyCode();
        var requestPartId = user.ParticipantId();
        ArgumentNullException.ThrowIfNull(requestAgencyIdentifierId);
        ArgumentNullException.ThrowIfNull(requestPartId);
    }
}
