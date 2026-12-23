using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using LazyCache;
using MapsterMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Scv.Api.Infrastructure;
using Scv.Core.Helpers.Extensions;
using Scv.Core.Infrastructure;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models.AccessControlManagement;
using Scv.Models.Location;

namespace Scv.Api.Services;

public class UserService(
    IAppCache cache,
    IMapper mapper,
    ILogger<UserService> logger,
    IRepositoryBase<User> userRepo,
    IRepositoryBase<Group> groupRepo,
    IRepositoryBase<Role> roleRepo,
    IPermissionRepository permissionRepo,
    ILocationService locationService,
    IHttpContextAccessor httpContextAccessor
) : CrudServiceBase<IRepositoryBase<User>, User, UserDto>(
        cache,
        mapper,
        logger,
        userRepo), IUserService
{
    private readonly IRepositoryBase<Group> _groupRepo = groupRepo;
    private readonly IRepositoryBase<Role> _roleRepo = roleRepo;
    private readonly IPermissionRepository _permissionRepo = permissionRepo;
    private readonly ILocationService _locationService = locationService;

    public override string CacheName => "GetUsersAsync";

    public override async Task<OperationResult<UserDto>> ValidateAsync(UserDto dto, bool isEdit = false)
    {
        var errors = new List<string>();

        var userNotExist = await this.Repo.GetByIdAsync(dto.Id);
        if (isEdit && userNotExist == null)
        {
            errors.Add("User ID is not found.");
        }

        var usersWithEmail = await this.Repo.FindAsync(u => u.Email == dto.Email);
        if (usersWithEmail.Any(user => !isEdit || user.Id != dto.Id))
        {
            errors.Add("Email address is already used.");
        }

        // Check if group ids are all valid
        var existingGroupIds = (await _groupRepo.GetAllAsync()).Select(p => p.Id);
        if (!dto.GroupIds.All(id => existingGroupIds.Contains(id)))
        {
            errors.Add("Found one or more invalid group IDs.");
        }

        return errors.Count != 0
            ? OperationResult<UserDto>.Failure([.. errors])
            : OperationResult<UserDto>.Success(dto);
    }

    public async Task<UserDto> GetWithPermissionsAsync(string email)
    {
        var result = await this.Repo.FindAsync(u => u.Email == email);
        if (result == null || !result.Any())
        {
            this.Logger.LogInformation("User with the provided email is not found");
            return null;
        }

        return await PopulateUserPermissionsAndRolesAsync(this.Mapper.Map<UserDto>(result.Single()));
    }

    public async Task<UserDto> GetForPcssSyncAsync(string guid, string email)
    {
        var user = (await Repo.FindAsync(u => u.NativeGuid == guid)).SingleOrDefault();
        if (user == null && !string.IsNullOrWhiteSpace(email))
        {
            user = (await Repo.FindAsync(u => u.Email == email)).SingleOrDefault();
        }

        return user == null ? null : Mapper.Map<UserDto>(user);
    }

    public async Task<OperationResult> UpdateFromPcssAsync(UserDto dto)
    {
        try
        {
            var user = await Repo.GetByIdAsync(dto.Id);
            if (user == null)
            {
                return OperationResult.Failure("User not found.");
            }

            user.NativeGuid = dto.NativeGuid;
            user.FirstName = dto.FirstName ?? user.FirstName;
            user.LastName = dto.LastName ?? user.LastName;
            user.Email = dto.Email?.ToLower() ?? user.Email;
            user.JudgeId = dto.JudgeId;
            user.IsActive = dto.IsActive;
            user.IsPendingRegistration = dto.IsPendingRegistration;
            user.GroupIds = dto.GroupIds.DistinctList() ?? [];
            user.RoleIds = dto.RoleIds.DistinctList() ?? [];

            await Repo.UpdateAsync(user);
            InvalidateCache(CacheName);
            return OperationResult.Success();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unable to save PCSS synchronization for user {UserId}.", dto.Id.SanitizeForLog());
            return OperationResult.Failure("Unable to save PCSS synchronization.");
        }
    }

    public async Task<UserDto> GetByIdWithPermissionsAsync(string userId)
    {
        var traceIdentifier = Http504Diagnostics.GetTraceIdentifier(httpContextAccessor.HttpContext, Logger);
        var user = await Http504Diagnostics.TimeAsync(Logger, traceIdentifier, "Authorization user retrieval",
            () => GetByIdAsync(userId));
        if (user == null)
        {
            this.Logger.LogInformation("User with id: {UserId} is not found", userId.SanitizeForLog());
            return null;
        }

        return await PopulateUserPermissionsAndRolesAsync(user);
    }
    public async Task<UserDto> GetByJudgeIdAsync(int judgeId)
    {
        var result = await this.Repo.FindAsync(u => u.JudgeId == judgeId);
        if (result == null || !result.Any())
        {
            this.Logger.LogInformation("User with judge id: {JudgeId} is not found", judgeId);
            return null;
        }

        return Mapper.Map<UserDto>(result.Single());
    }

    private async Task<UserDto> PopulateUserPermissionsAndRolesAsync(UserDto user)
    {
        // Find user's groups
        if (user.GroupIds.Count == 0)
        {
            this.Logger.LogInformation("User does not have any Groups");
            return user;
        }

        var traceIdentifier = Http504Diagnostics.GetTraceIdentifier(httpContextAccessor.HttpContext, Logger);
        var groups = await Http504Diagnostics.TimeAsync(Logger, traceIdentifier, "Authorization group retrieval",
            () => _groupRepo.FindAsync(g => user.GroupIds.Contains(g.Id)));
        user.Groups = [.. groups.Select(g => g.Name)];

        // Get user's role ids from groups if user does not have any direct roles assigned. Works for now until current Groups are
        // narrowed down to be functional. Long term solution should be combining roles from both user and groups.
        if (user.RoleIds.Count == 0)
        {
            var groupRoleIds = groups.SelectMany(g => g.RoleIds).ToList();
            if (groupRoleIds.Count != 0)
            {
                user.RoleIds = groupRoleIds;
            }
        }

        // Find user's roles
        if (user.RoleIds.Count == 0)
        {
            this.Logger.LogInformation("User does not have any Roles");
            return user;
        }

        // Get all role names
        var roles = (await Http504Diagnostics.TimeAsync(Logger, traceIdentifier, "Authorization role retrieval",
            () => _roleRepo.FindAsync(r => user.RoleIds.Contains(r.Id)))).Select(r => r.Name).ToList();
        user.Roles = roles;

        // Get all permission codes
        var permissionIds = (await Http504Diagnostics.TimeAsync(Logger, traceIdentifier, "Authorization role permission ID retrieval",
            () => _roleRepo.FindAsync(r => user.RoleIds.Contains(r.Id)))).SelectMany(r => r.PermissionIds);
        if (!permissionIds.Any())
        {
            this.Logger.LogInformation("Role does not have any Permissions.");
            return user;
        }

        var permissions = (await Http504Diagnostics.TimeAsync(Logger, traceIdentifier, "Authorization permission retrieval",
            () => _permissionRepo.FindAsync(p => permissionIds.Contains(p.Id)))).Select(p => p.Code).ToList();
        user.Permissions = permissions;

        return user;
    }

    public async Task<OperationResult<UserDto>> MarkReleaseNotesViewedAsync(string userId, string version, DateTime viewedAtUtc)
    {
        Logger.LogInformation(
            "Marking release notes as viewed. UserId: {UserId}, Version: {Version}, ViewedAtUtc: {ViewedAtUtc}",
            userId.SanitizeForLog(),
            version.SanitizeForLog(),
            viewedAtUtc);

        if (string.IsNullOrWhiteSpace(userId))
        {
            return OperationResult<UserDto>.Failure("User ID is required.");
        }

        if (string.IsNullOrWhiteSpace(version))
        {
            return OperationResult<UserDto>.Failure("Version is required.");
        }

        try
        {
            var user = await Repo.GetByIdAsync(userId);
            if (user == null)
            {
                return OperationResult<UserDto>.Failure("User not found.");
            }

            user.ReleaseNotes ??= new UserReleaseNotes();
            user.ReleaseNotes.LastViewedVersion = version;
            user.ReleaseNotes.LastViewedAt = viewedAtUtc;

            await Repo.UpdateAsync(user);

            InvalidateCache(CacheName);

            var dto = Mapper.Map<UserDto>(user);
            return OperationResult<UserDto>.Success(dto);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error updating release notes for user {UserId}: {Message}", userId.SanitizeForLog(), ex.Message);
            return OperationResult<UserDto>.Failure("Error updating release notes.");
        }
    }
    public async Task<List<Location>> GetCourtCalendarLocations(ClaimsPrincipal user)
    {
        if (!TryGetHomeLocationIdValue(user, out var homeLocationIdValue))
        {
            return [];
        }

        var locations = (await _locationService.GetLocations()).ToList();
        var homeLocations = GetUserHomeLocations(homeLocationIdValue, locations);
        return GetLocationsForPermissions(
            user,
            Permission.COURT_CALENDAR_ACTIVITY_REGION,
            Permission.COURT_CALENDAR_ACTIVITY_PROVINCE,
            homeLocations,
            locations);
    }

    public async Task<List<Location>> GetJudicialListingLocations(ClaimsPrincipal user)
    {
        if (!TryGetHomeLocationIdValue(user, out var homeLocationIdValue))
        {
            return [];
        }

        var locations = (await _locationService.GetLocations()).ToList();
        var homeLocations = GetUserHomeLocations(homeLocationIdValue, locations);
        return GetLocationsForPermissions(
            user,
            Permission.JUDICIAL_LISTING_ACTIVITY_REGION,
            Permission.JUDICIAL_LISTING_ACTIVITY_PROVINCE,
            homeLocations,
            locations);
    }

    public async Task<List<Location>> GetRotaAdminLocations(ClaimsPrincipal user)
    {
        if (!TryGetHomeLocationIdValue(user, out var homeLocationIdValue))
        {
            return [];
        }

        var locations = (await _locationService.GetLocations()).ToList();
        var homeLocations = GetUserHomeLocations(homeLocationIdValue, locations);
        return GetLocationsForPermissions(
            user,
            Permission.ROTA_ADMIN_REGION,
            Permission.ROTA_ADMIN_PROVINCE,
            homeLocations,
            locations);
    }

    private static List<Location> GetLocationsForPermissions(
        ClaimsPrincipal user,
        string regionPermission,
        string provincePermission,
        List<Location> homeLocations,
        List<Location> locations)
    {
        var permissions = user.Permissions();

        if (permissions.Contains(regionPermission))
        {
            return GetUserRegionLocations(homeLocations, locations);
        }

        if (permissions.Contains(provincePermission))
        {
            return locations;
        }

        return homeLocations;
    }

    private static List<Location> GetUserRegionLocations(List<Location> homeLocations, List<Location> locations)
    {
        var homeLocation = homeLocations.FirstOrDefault();
        if (homeLocation == null)
        {
            return homeLocations;
        }

        var regionCd = homeLocation.RegionCd;
        if (string.IsNullOrWhiteSpace(regionCd))
        {
            return homeLocations;
        }

        return [.. locations
            .Where(loc => !string.IsNullOrWhiteSpace(loc.RegionCd) &&
                string.Equals(loc.RegionCd, regionCd, StringComparison.OrdinalIgnoreCase))];
    }

    private static List<Location> GetUserHomeLocations(string homeLocationIdValue, List<Location> locations)
    {
        return [.. locations.Where(loc => loc.LocationId == homeLocationIdValue)];
    }

    private static bool TryGetHomeLocationIdValue(ClaimsPrincipal user, out string homeLocationIdValue)
    {
        homeLocationIdValue = null;

        var homeLocationId = user?.JudgeHomeLocationId();
        if (homeLocationId == null || homeLocationId == 0)
        {
            return false;
        }

        homeLocationIdValue = homeLocationId.ToString();
        return true;
    }

    public Task<OperationResult> UploadSignatureAsync(string userId, byte[] signature, string contentType) =>
        UploadUserImageAsync(userId, signature, contentType, (user, image, type) =>
        {
            user.Signature = image;
            user.SignatureContentType = type;
        }, "signature");

    public Task<OperationResult> UploadInitialsAsync(string userId, byte[] initials, string contentType) =>
        UploadUserImageAsync(userId, initials, contentType, (user, image, type) =>
        {
            user.Initials = image;
            user.InitialsContentType = type;
        }, "initials");

    public Task<OperationResult<UserImageDto>> GetSignatureAsync(string userId, int judgeId) =>
        GetUserImageAsync(userId, user => (user.Signature, user.SignatureContentType), "signature", judgeId);

    public Task<OperationResult<UserImageDto>> GetInitialsAsync(string userId, int judgeId) =>
        GetUserImageAsync(userId, user => (user.Initials, user.InitialsContentType), "initials", judgeId);

    #region Private Methods

    private async Task<OperationResult> UploadUserImageAsync(
        string userId,
        byte[] image,
        string contentType,
        Action<User, byte[], string> assignImage,
        string imageType)
    {
        var user = await this.Repo.GetByIdAsync(userId);
        if (user == null)
        {
            this.Logger.LogWarning("User with id: {UserId} is not found", userId.SanitizeForLog());
            return OperationResult.Failure("User not found.");
        }

        try
        {
            assignImage(user, image, contentType);

            await this.Repo.UpdateAsync(user);
            InvalidateCache(CacheName);

            return OperationResult.Success();
        }
        catch (Exception ex)
        {
            this.Logger.LogError(ex, "Error uploading {ImageType}: {Message}", imageType, ex.Message);
            return OperationResult.Failure($"Error uploading {imageType}.");
        }
    }

    private async Task<OperationResult<UserImageDto>> GetUserImageAsync(
        string userId,
        Func<User, (byte[] Content, string ContentType)> getImage,
        string imageType,
        int judgeId)
    {
        var user = (await this.Repo.FindAsync(u => u.Id == userId && u.JudgeId == judgeId))?.FirstOrDefault();
        if (user == null)
        {
            this.Logger.LogWarning("User with id: {UserId} is not found", userId.SanitizeForLog());
            return OperationResult<UserImageDto>.Failure("User not found.");
        }

        var (content, contentType) = getImage(user);
        if (content == null || content.Length == 0)
        {
            return OperationResult<UserImageDto>.Failure($"User does not have {imageType}.");
        }

        return OperationResult<UserImageDto>.Success(new UserImageDto
        {
            Content = content,
            ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
        });
    }

    #endregion

}
