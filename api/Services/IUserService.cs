using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Scv.Core.Infrastructure;
using Scv.Models.AccessControlManagement;
using Scv.Models.Location;

namespace Scv.Api.Services
{
    public interface IUserService : ICrudService<UserDto>
    {
        Task<UserDto> GetWithPermissionsAsync(string email);
        Task<UserDto> GetByGuidWithPermissionsAsync(string guid);
        Task<UserDto> GetByIdWithPermissionsAsync(string userId);
        Task<UserDto> GetByJudgeIdAsync(int judgeId);
        Task<Dictionary<int, string>> GetJudgeEmailsAsync(int[] judgeIds);
        Task<List<Location>> GetCourtCalendarLocations(ClaimsPrincipal user);
        Task<List<Location>> GetJudicialListingLocations(ClaimsPrincipal user);
        Task<List<Location>> GetRotaAdminLocations(ClaimsPrincipal user);
        Task<OperationResult<UserDto>> MarkReleaseNotesViewedAsync(string userId, string version, DateTime viewedAtUtc);
        Task<OperationResult> UploadSignatureAsync(string userId, byte[] signature, string contentType);
        Task<OperationResult> UploadInitialsAsync(string userId, byte[] initials, string contentType);
        Task<OperationResult<UserImageDto>> GetSignatureAsync(string userId, int judgeId);
        Task<OperationResult<UserImageDto>> GetInitialsAsync(string userId, int judgeId);
    }
}
