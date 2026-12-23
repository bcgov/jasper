using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Threading.Tasks;
using Bogus;
using FluentAssertions;
using LazyCache;
using LazyCache.Providers;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Scv.Api.Infrastructure.Mappings;
using Scv.Api.Services;
using Scv.Core.Helpers;
using Scv.Db.Contexts;
using Scv.Db.Models;
using Scv.Db.Repositories;
using Scv.Models.AccessControlManagement;
using Scv.Models.Location;
using Xunit;

namespace tests.api.Services;

public class UserServiceTests : ServiceTestBase
{
    private readonly Faker _faker;
    private readonly Mock<IRepositoryBase<User>> _mockUserRepo;
    private readonly Mock<IRepositoryBase<Group>> _mockGroupRepo;
    private readonly Mock<IRepositoryBase<Role>> _mockRoleRepo;
    private readonly Mock<IPermissionRepository> _mockPermissionRepo;
    private readonly Mock<ILocationService> _mockLocationService;
    private readonly Mock<ILogger<UserService>> _logger = new();
    private readonly Mock<IHttpContextAccessor> _httpContextAccessor = new();
    private readonly UserService _userService;

    public UserServiceTests()
    {
        _faker = new Faker();

        // Setup Cache
        var cachingService = new CachingService(new Lazy<ICacheProvider>(() =>
            new MemoryCacheProvider(new MemoryCache(new MemoryCacheOptions()))));

        // IMapper setup
        var config = new TypeAdapterConfig();
        config.Apply(new AccessControlManagementMapping());
        var mapper = new Mapper(config);

        _mockUserRepo = new Mock<IRepositoryBase<User>>();
        _mockGroupRepo = new Mock<IRepositoryBase<Group>>();
        _mockRoleRepo = new Mock<IRepositoryBase<Role>>();
        _mockPermissionRepo = new Mock<IPermissionRepository>();

        _mockLocationService = new Mock<ILocationService>(MockBehavior.Strict);

        _userService = new UserService(
            cachingService,
            mapper,
            _logger.Object,
            _mockUserRepo.Object,
            _mockGroupRepo.Object,
            _mockRoleRepo.Object,
            _mockPermissionRepo.Object,
            _mockLocationService.Object,
            _httpContextAccessor.Object);
    }

    private static ClaimsPrincipal BuildClaimsPrincipal(int? homeLocationId, params string[] permissions)
    {
        var claims = new List<Claim>();

        if (homeLocationId.HasValue)
        {
            claims.Add(new Claim(CustomClaimTypes.JudgeHomeLocationId, homeLocationId.Value.ToString()));
        }

        if (permissions != null)
        {
            claims.AddRange(permissions
                .Where(permission => !string.IsNullOrWhiteSpace(permission))
                .Select(permission => new Claim(CustomClaimTypes.Permission, permission)));
        }

        var identity = new ClaimsIdentity(claims, "test");
        return new ClaimsPrincipal(identity);
    }

    private static void AssertLocationIds(IEnumerable<Location> locations, params string[] expectedIds)
    {
        Assert.Equal(
            expectedIds.OrderBy(id => id),
            locations.Select(location => location.LocationId).OrderBy(id => id));
    }

    private static List<Location> BuildLocations()
    {
        var locations = new List<Location>
        {
            Location.Create("Location 1", "L1", "1", true, null),
            Location.Create("Location 2", "L2", "2", true, null),
            Location.Create("Location 3", "L3", "3", true, null),
            Location.Create("Location 4", "L4", "4", true, null)
        };

        locations[0].RegionCd = "N";
        locations[1].RegionCd = "N";
        locations[2].RegionCd = "S";
        locations[3].RegionCd = null;

        return locations;
    }

    [Fact]
    public async Task ValidateUserDto_ShouldReturnFailure_WhenUserIsNullOnEdit()
    {
        var dto = new UserDto
        {
            Id = ObjectId.GenerateNewId().ToString()
        };

        _mockUserRepo.Setup(g => g.GetByIdAsync(It.IsAny<string>())).ReturnsAsync((User)null);

        var result = await _userService.ValidateAsync(dto, true);

        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("User ID is not found.", result.Errors[0]);
    }

    [Fact]
    public async Task ValidateUserDto_ShouldReturnFailure_WhenGroupIdsAreInvalid()
    {
        var dto = new UserDto
        {
            Id = ObjectId.GenerateNewId().ToString(),
            GroupIds = [ObjectId.GenerateNewId().ToString()]
        };

        _mockUserRepo.Setup(g => g.GetByIdAsync(It.IsAny<string>())).ReturnsAsync(
            new User
            {
                FirstName = _faker.Person.FirstName,
                LastName = _faker.Person.LastName,
                Email = _faker.Person.Email,
            });
        _mockGroupRepo
            .Setup(g => g.GetAllAsync())
            .ReturnsAsync([
                new Group
                {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Name = _faker.Lorem.Word(),
                    Description = _faker.Lorem.Paragraph()
                }
            ]);

        var result = await _userService.ValidateAsync(dto, false);

        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("Found one or more invalid group IDs.", result.Errors[0]);
    }

    [Fact]
    public async Task ValidateUserDto_ShouldReturnSuccess()
    {
        var dto = new UserDto
        {
            Id = ObjectId.GenerateNewId().ToString(),
            GroupIds = [ObjectId.GenerateNewId().ToString()]
        };

        _mockUserRepo.Setup(g => g.GetByIdAsync(It.IsAny<string>())).ReturnsAsync(
            new User
            {
                FirstName = _faker.Person.FirstName,
                LastName = _faker.Person.LastName,
                Email = _faker.Person.Email,
            });
        _mockGroupRepo
            .Setup(r => r.GetAllAsync())
            .ReturnsAsync([
                new Group {
                    Id = dto.GroupIds[0],
                    Name = _faker.Lorem.Word(),
                    Description = _faker.Lorem.Paragraph()
                }
            ]);

        var result = await _userService.ValidateAsync(dto, false);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task DeleteUserAsync_ShouldReturnSuccess()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);

        _mockUserRepo.Setup(r => r.GetByIdAsync(fakeId)).ReturnsAsync(new User
        {
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = _faker.Person.Email,
        });
        _mockUserRepo.Setup(r => r.DeleteAsync(It.IsAny<User>())).Returns(Task.CompletedTask);

        var result = await _userService.DeleteAsync(fakeId);

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        _mockUserRepo.Verify(r => r.GetByIdAsync(fakeId), Times.Once);
        _mockUserRepo.Verify(r => r.DeleteAsync(It.IsAny<User>()), Times.Once);
    }

    [Fact]
    public async Task DeleteUserAsync_ShouldReturnFailure_WhenIdIsInvalid()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);

        _mockUserRepo.Setup(r => r.GetByIdAsync(fakeId)).ReturnsAsync((User)null);
        _mockUserRepo.Setup(r => r.DeleteAsync(It.IsAny<User>())).Returns(Task.CompletedTask);

        var result = await _userService.DeleteAsync(fakeId);

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("Entity not found.", result.Errors[0]);
        _mockUserRepo.Verify(r => r.GetByIdAsync(fakeId), Times.Once);
        _mockUserRepo.Verify(r => r.DeleteAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task DeleteUserAsync_ShouldReturnFailure_WhenExceptionIsThrown()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);

        _mockUserRepo.Setup(r => r.GetByIdAsync(fakeId)).Throws<InvalidOperationException>();
        _mockUserRepo.Setup(r => r.DeleteAsync(It.IsAny<User>())).Returns(Task.CompletedTask);

        var result = await _userService.DeleteAsync(fakeId);

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("Error when deleting data.", result.Errors[0]);
        _mockUserRepo.Verify(r => r.GetByIdAsync(fakeId), Times.Once);
        _mockUserRepo.Verify(r => r.DeleteAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task ValidateUserDto_ShouldReturnFailure_WhenEmailIsAlreadyUsedOnEdit()
    {
        var dto = new UserDto
        {
            Id = ObjectId.GenerateNewId().ToString()
        };

        _mockUserRepo.Setup(g => g.GetByIdAsync(It.IsAny<string>())).ReturnsAsync(new User
        {
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = dto.Email,
        });
        _mockUserRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([new User
            {
                FirstName = _faker.Person.FirstName,
                LastName = _faker.Person.LastName,
                Email = dto.Email,
            }]);

        var result = await _userService.ValidateAsync(dto, true);

        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("Email address is already used.", result.Errors[0]);
    }

    [Fact]
    public async Task ValidateUserDto_ShouldReturnFailure_WhenEmailIsAlreadyUsedOnAdd()
    {
        var dto = new UserDto
        {
            Id = ObjectId.GenerateNewId().ToString()
        };

        var mockUser = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = dto.Email,
        };

        _mockUserRepo.Setup(g => g.GetByIdAsync(It.IsAny<string>())).ReturnsAsync(mockUser);
        _mockUserRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([mockUser]);

        var result = await _userService.ValidateAsync(dto, false);

        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("Email address is already used.", result.Errors[0]);
    }

    [Fact]
    public async Task GetWithPermissions_ShouldReturnNull_WhenEmailDoesNotExist()
    {
        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync((IEnumerable<User>)null);

        var result = await _userService.GetWithPermissionsAsync(_faker.Internet.Email());

        Assert.Null(result);
        _mockUserRepo.Verify(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()), Times.Once());
    }

    [Fact]
    public async Task GetWithPermissions_ShouldReturnNull_WhenEmailDoesNotExistAndReturnsEmpty()
    {
        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([]);

        var result = await _userService.GetWithPermissionsAsync(_faker.Internet.Email());

        Assert.Null(result);
        _mockUserRepo.Verify(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()), Times.Once());
    }

    [Fact]
    public async Task GetWithPermissions_ShouldReturnUserWithoutPermissions_WhenUserGroupIsEmpty()
    {
        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    FirstName = _faker.Person.FirstName,
                    LastName = _faker.Person.LastName,
                    Email = _faker.Internet.Email()
                }
            ]);

        var result = await _userService.GetWithPermissionsAsync(_faker.Internet.Email());

        Assert.NotNull(result);
        Assert.Empty(result.Groups ?? []);
        Assert.Empty(result.Roles ?? []);
        Assert.Empty(result.Permissions ?? []);
        _mockUserRepo.Verify(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()), Times.Once());
    }

    [Fact]
    public async Task GetWithPermissions_ShouldReturnEarly_WhenUserAndGroupsHaveNoRoleIds()
    {
        var groupName = _faker.Lorem.Word();

        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([
                new() {
                Id = ObjectId.GenerateNewId().ToString(),
                FirstName = _faker.Person.FirstName,
                LastName = _faker.Person.LastName,
                Email = _faker.Internet.Email(),
                GroupIds = [ObjectId.GenerateNewId().ToString()],
                RoleIds = []
            }
            ]);
        _mockGroupRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()))
            .ReturnsAsync([
                new() {
                Id = ObjectId.GenerateNewId().ToString(),
                Name = groupName,
                Description = _faker.Lorem.Paragraph(),
                RoleIds = []
            }
            ]);

        var result = await _userService.GetWithPermissionsAsync(_faker.Internet.Email());

        Assert.NotNull(result);
        Assert.Contains(groupName, result.Groups);
        Assert.Empty(result.RoleIds);
        Assert.Empty(result.Roles ?? []);
        Assert.Empty(result.Permissions ?? []);
        _mockRoleRepo.Verify(r => r.FindAsync(It.IsAny<Expression<Func<Role, bool>>>()), Times.Never);
        _mockPermissionRepo.Verify(p => p.FindAsync(It.IsAny<Expression<Func<Permission, bool>>>()), Times.Never);
    }

    [Fact]
    public async Task GetWithPermissions_ShouldReturnUserWithoutPermissions_WhenRoleIdsIsEmpty()
    {
        var groupName = _faker.Lorem.Word();

        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    FirstName = _faker.Person.FirstName,
                    LastName = _faker.Person.LastName,
                    Email = _faker.Internet.Email(),
                    GroupIds = [ObjectId.GenerateNewId().ToString()]
                }
            ]);
        _mockGroupRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Name = groupName,
                    Description = _faker.Lorem.Paragraph()
                }
            ]);

        var result = await _userService.GetWithPermissionsAsync(_faker.Internet.Email());

        Assert.NotNull(result);
        Assert.Contains(groupName, result.Groups);
        Assert.Empty(result.Roles ?? []);
        Assert.Empty(result.Permissions ?? []);
        _mockUserRepo.Verify(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()), Times.Once());
        _mockGroupRepo.Verify(g => g.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()), Times.Once());
    }

    [Fact]
    public async Task GetWithPermissions_ShouldReturnUserWithoutPermissions_WhenPermissionIdsIsEmpty()
    {
        var groupName = _faker.Lorem.Word();
        var roleName = _faker.Lorem.Word();

        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    FirstName = _faker.Person.FirstName,
                    LastName = _faker.Person.LastName,
                    Email = _faker.Internet.Email(),
                    GroupIds = [ObjectId.GenerateNewId().ToString()],
                    RoleIds = [ObjectId.GenerateNewId().ToString()]
                }
            ]);
        _mockGroupRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Name = groupName,
                    Description = _faker.Lorem.Paragraph(),
                    RoleIds = [ObjectId.GenerateNewId().ToString()]
                }
            ]);
        _mockRoleRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Role, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Name = roleName,
                    Description = _faker.Lorem.Paragraph(),
                    PermissionIds = [ObjectId.GenerateNewId().ToString()]
                }
            ]);

        var result = await _userService.GetWithPermissionsAsync(_faker.Internet.Email());

        Assert.NotNull(result);
        Assert.Contains(groupName, result.Groups);
        Assert.Contains(roleName, result.Roles);
        Assert.Empty(result.Permissions ?? []);
        _mockUserRepo.Verify(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()), Times.Once());
        _mockGroupRepo.Verify(g => g.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()), Times.Once());
        _mockRoleRepo.Verify(g => g.FindAsync(It.IsAny<Expression<Func<Role, bool>>>()), Times.Exactly(2));
    }

    [Fact]
    public async Task GetWithPermissions_ShouldReturnUserPermissions()
    {
        var groupName = _faker.Lorem.Word();
        var roleName = _faker.Lorem.Word();
        var permissionCode = _faker.Lorem.Word();

        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    FirstName = _faker.Person.FirstName,
                    LastName = _faker.Person.LastName,
                    Email = _faker.Internet.Email(),
                    GroupIds = [ObjectId.GenerateNewId().ToString()],
                    RoleIds = [ObjectId.GenerateNewId().ToString()]
                }
            ]);
        _mockGroupRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Name = groupName,
                    Description = _faker.Lorem.Paragraph(),
                    RoleIds = [ObjectId.GenerateNewId().ToString()]
                }
            ]);
        _mockRoleRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Role, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Name = roleName,
                    Description = _faker.Lorem.Paragraph(),
                    PermissionIds = [ObjectId.GenerateNewId().ToString()]
                }
            ]);
        _mockPermissionRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Permission, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Name = _faker.Lorem.Word(),
                    Code = permissionCode,
                    Description = _faker.Lorem.Paragraph(),
                }
            ]);

        var result = await _userService.GetWithPermissionsAsync(_faker.Internet.Email());

        Assert.NotNull(result);
        Assert.Contains(groupName, result.Groups);
        Assert.Contains(roleName, result.Roles);
        Assert.Contains(permissionCode, result.Permissions);
        _mockUserRepo.Verify(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()), Times.Once());
        _mockGroupRepo.Verify(g => g.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()), Times.Once());
        _mockRoleRepo.Verify(g => g.FindAsync(It.IsAny<Expression<Func<Role, bool>>>()), Times.Exactly(2));
        _mockPermissionRepo.Verify(g => g.FindAsync(It.IsAny<Expression<Func<Permission, bool>>>()), Times.Once());
    }

    [Fact]
    public async Task GetForPcssSyncAsync_ShouldFallBackToEmailWithoutPopulatingInheritedRoles()
    {
        const string email = "user@example.com";
        var user = new User { FirstName = "Test", LastName = "User", Email = email, GroupIds = ["group"] };
        _mockUserRepo.Setup(repo => repo.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync((Expression<Func<User, bool>> predicate) => new[] { user }.Where(predicate.Compile()).ToList());

        var result = await _userService.GetForPcssSyncAsync("guid", email);

        Assert.Equal(user.Id, result.Id);
        Assert.Empty(result.RoleIds);
        _mockGroupRepo.Verify(repo => repo.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()), Times.Never);
    }

    [Fact]
    public async Task UpdateFromPcssAsync_PersistsNullJudgeIdAndKeepsInheritedRolesAndUnrelatedFields()
    {
        var config = new TypeAdapterConfig();
        config.Apply(new AccessControlManagementMapping());
        var options = new DbContextOptionsBuilder<JasperDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new UserPersistenceContext(options);
        var repo = new RepositoryBase<User>(context, Mock.Of<IMongoDatabase>());
        var service = new UserService(Mock.Of<IAppCache>(), new Mapper(config), Mock.Of<ILogger<UserService>>(), repo,
            _mockGroupRepo.Object, _mockRoleRepo.Object, _mockPermissionRepo.Object, _mockLocationService.Object,
            _httpContextAccessor.Object);
        var user = new User
        {
            FirstName = "Test",
            LastName = "User",
            Email = "user@example.com",
            IsActive = true,
            IsPendingRegistration = true,
            JudgeId = 123,
            GroupIds = ["group"],
            ADUsername = "manual-ad",
            UserGuid = "idir-id",
            Signature = [1],
            SignatureContentType = "image/png",
            Initials = [2],
            InitialsContentType = "image/png",
            ReleaseNotes = new UserReleaseNotes { LastViewedVersion = "1.0.0" }
        };
        await repo.AddAsync(user);
        _mockGroupRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()))
            .ReturnsAsync([new Group { Id = "group", Name = "Judiciary", Description = "Judiciary group", RoleIds = ["judge"] }]);
        _mockRoleRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<Role, bool>>>()))
            .ReturnsAsync([new Role { Id = "judge", Name = "Judge", Description = "Judge role" }]);

        var dto = await service.GetForPcssSyncAsync("guid", user.Email);
        dto.JudgeId = null;
        dto.NativeGuid = "guid";
        dto.IsPendingRegistration = false;
        var result = await service.UpdateFromPcssAsync(dto);
        context.ChangeTracker.Clear();
        var persisted = await repo.GetByIdAsync(user.Id);
        var resolved = await service.GetByIdWithPermissionsAsync(user.Id);

        Assert.True(result.Succeeded);
        Assert.Null(persisted.JudgeId);
        Assert.Equal("guid", persisted.NativeGuid);
        Assert.False(persisted.IsPendingRegistration);
        Assert.Empty(persisted.RoleIds);
        Assert.Equal("Judge", Assert.Single(resolved.Roles));
        Assert.Equal("manual-ad", persisted.ADUsername);
        Assert.Equal("idir-id", persisted.UserGuid);
        Assert.Equal(new byte[] { 1 }, persisted.Signature);
        Assert.Equal(new byte[] { 2 }, persisted.Initials);
        Assert.Equal("1.0.0", persisted.ReleaseNotes.LastViewedVersion);
    }

    private sealed class UserPersistenceContext(DbContextOptions<JasperDbContext> options) : JasperDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            foreach (var entity in modelBuilder.Model.GetEntityTypes()
                .Where(entity => entity.ClrType != typeof(User) && entity.ClrType != typeof(UserReleaseNotes)).ToList())
            {
                modelBuilder.Ignore(entity.ClrType);
            }

            modelBuilder.Entity<User>().HasKey(user => user.Id);
            modelBuilder.Entity<User>().OwnsOne(user => user.ReleaseNotes);
        }
    }

    [Fact]
    public async Task GetByIdWithPermissionsAsync_ShouldReturnNull_WhenUserNotFound()
    {
        var fakeId = ObjectId.GenerateNewId().ToString();

        _mockUserRepo
            .Setup(u => u.GetByIdAsync(fakeId))
            .ReturnsAsync((User)null);

        var result = await _userService.GetByIdWithPermissionsAsync(fakeId);

        Assert.Null(result);
        _mockUserRepo.Verify(u => u.GetByIdAsync(fakeId), Times.Once());
    }

    [Theory]
    [InlineData("/api/cases", true)]
    [InlineData("/api/users", false)]
    public async Task GetByIdWithPermissionsAsync_ReturnsPermissionsAndLogsTargetQueries(string path, bool shouldLog)
    {
        const string traceIdentifier = "authorization-trace";
        var httpContext = new DefaultHttpContext { TraceIdentifier = traceIdentifier };
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Path = path;
        _httpContextAccessor.SetupGet(a => a.HttpContext).Returns(httpContext);
        _logger.Setup(l => l.IsEnabled(LogLevel.Debug)).Returns(true);

        var groupName = _faker.Lorem.Word();
        var roleName = _faker.Lorem.Word();
        var permissionCode = _faker.Lorem.Word();
        var fakeId = ObjectId.GenerateNewId().ToString();

        _mockUserRepo
            .Setup(u => u.GetByIdAsync(fakeId))
            .ReturnsAsync(new User
            {
                Id = fakeId,
                FirstName = _faker.Person.FirstName,
                LastName = _faker.Person.LastName,
                Email = _faker.Internet.Email(),
                GroupIds = [ObjectId.GenerateNewId().ToString()],
                RoleIds = [ObjectId.GenerateNewId().ToString()]
            });
        _mockGroupRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Name = groupName,
                    Description = _faker.Lorem.Paragraph(),
                    RoleIds = [ObjectId.GenerateNewId().ToString()]
                }
            ]);
        _mockRoleRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Role, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Name = roleName,
                    Description = _faker.Lorem.Paragraph(),
                    PermissionIds = [ObjectId.GenerateNewId().ToString()]
                }
            ]);
        _mockPermissionRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Permission, bool>>>()))
            .ReturnsAsync([
                new() {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Name = _faker.Lorem.Word(),
                    Code = permissionCode,
                    Description = _faker.Lorem.Paragraph(),
                }
            ]);

        var result = await _userService.GetByIdWithPermissionsAsync(fakeId);

        result.Should().BeEquivalentTo(new
        {
            Groups = new[] { groupName },
            Roles = new[] { roleName },
            Permissions = new[] { permissionCode }
        });
        _mockUserRepo.Verify(u => u.GetByIdAsync(fakeId), Times.Once());
        _mockGroupRepo.Verify(g => g.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()), Times.Once());
        _mockRoleRepo.Verify(r => r.FindAsync(It.IsAny<Expression<Func<Role, bool>>>()), Times.Exactly(2));
        _mockPermissionRepo.Verify(p => p.FindAsync(It.IsAny<Expression<Func<Permission, bool>>>()), Times.Once());

        var events = _logger.Invocations
            .Where(i => i.Method.Name == nameof(ILogger.Log) && Equals(i.Arguments[0], LogLevel.Debug))
            .Select(i => ((IEnumerable<KeyValuePair<string, object>>)i.Arguments[2]).ToDictionary(p => p.Key, p => p.Value))
            .ToArray();
        if (!shouldLog)
        {
            events.Should().BeEmpty();
            return;
        }

        events.Select(e => e["Operation"]).Should().Equal(
            "Authorization user retrieval", "Authorization user retrieval",
            "Authorization group retrieval", "Authorization group retrieval",
            "Authorization role retrieval", "Authorization role retrieval",
            "Authorization role permission ID retrieval", "Authorization role permission ID retrieval",
            "Authorization permission retrieval", "Authorization permission retrieval");
        events.Should().AllSatisfy(e => e.Should().Contain("TraceIdentifier", traceIdentifier));
        for (var index = 0; index < events.Length; index += 2)
        {
            events[index].Should().HaveCount(3).And
                .Contain("{OriginalFormat}", "504 Diagnostic: {Operation} started {TraceIdentifier}");
            events[index + 1].Should().HaveCount(5).And.Contain("Outcome", "Completed")
                .And.ContainKey("ElapsedMilliseconds");
        }
    }

    [Fact]
    public async Task GetByJudgeIdAsync_ShouldReturnNull_WhenJudgeIdDoesNotExist()
    {
        var judgeId = _faker.Random.Int(1, 1000);

        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync((IEnumerable<User>)null);

        var result = await _userService.GetByJudgeIdAsync(judgeId);

        Assert.Null(result);
        _mockUserRepo.Verify(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()), Times.Once());
    }

    [Fact]
    public async Task GetByJudgeIdAsync_ShouldReturnNull_WhenJudgeIdDoesNotExistAndReturnsEmpty()
    {
        var judgeId = _faker.Random.Int(1, 1000);

        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([]);

        var result = await _userService.GetByJudgeIdAsync(judgeId);

        Assert.Null(result);
        _mockUserRepo.Verify(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()), Times.Once());
    }

    [Fact]
    public async Task GetByJudgeIdAsync_ShouldReturnUser_WhenJudgeIdExists()
    {
        var judgeId = _faker.Random.Int(1, 1000);
        var expectedUser = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = _faker.Internet.Email(),
            JudgeId = judgeId
        };

        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([expectedUser]);

        var result = await _userService.GetByJudgeIdAsync(judgeId);

        Assert.NotNull(result);
        Assert.Equal(expectedUser.Id, result.Id);
        Assert.Equal(expectedUser.FirstName, result.FirstName);
        Assert.Equal(expectedUser.LastName, result.LastName);
        Assert.Equal(expectedUser.Email, result.Email);
        Assert.Equal(expectedUser.JudgeId, result.JudgeId);
        _mockUserRepo.Verify(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()), Times.Once());
    }

    [Fact]
    public async Task GetCourtCalendarLocations_ShouldReturnEmpty_WhenHomeLocationMissing()
    {
        var result = await _userService.GetCourtCalendarLocations(null);

        Assert.Empty(result);
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Never);
    }

    [Fact]
    public async Task GetCourtCalendarLocations_ShouldReturnAllLocations_WhenRegionPermissionAndHomeLocationMissing()
    {
        var locations = BuildLocations();
        var user = BuildClaimsPrincipal(999, Permission.COURT_CALENDAR_ACTIVITY_REGION);

        _mockLocationService.Setup(l => l.GetLocations(false)).ReturnsAsync(locations);

        var result = await _userService.GetCourtCalendarLocations(user);

        Assert.Empty(result);
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Once);
    }

    [Fact]
    public async Task GetCourtCalendarLocations_ShouldReturnAllLocations_WhenProvincePermission()
    {
        var locations = BuildLocations();
        var user = BuildClaimsPrincipal(1, Permission.COURT_CALENDAR_ACTIVITY_PROVINCE);

        _mockLocationService.Setup(l => l.GetLocations(false)).ReturnsAsync(locations);

        var result = await _userService.GetCourtCalendarLocations(user);

        AssertLocationIds(result, "1", "2", "3", "4");
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Once);
    }

    [Fact]
    public async Task GetCourtCalendarLocations_ShouldReturnHomeLocation_WhenNoPermission()
    {
        var locations = BuildLocations();
        var user = BuildClaimsPrincipal(1);

        _mockLocationService.Setup(l => l.GetLocations(false)).ReturnsAsync(locations);

        var result = await _userService.GetCourtCalendarLocations(user);

        AssertLocationIds(result, "1");
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Once);
    }

    [Fact]
    public async Task GetJudicialListingLocations_ShouldReturnEmpty_WhenHomeLocationMissing()
    {
        var user = BuildClaimsPrincipal(null, Permission.JUDICIAL_LISTING_ACTIVITY_REGION);

        var result = await _userService.GetJudicialListingLocations(user);

        Assert.Empty(result);
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Never);
    }

    [Fact]
    public async Task GetJudicialListingLocations_ShouldReturnHomeLocation_WhenRegionPermissionAndRegionMissing()
    {
        var locations = BuildLocations();
        locations.First(l => l.LocationId == "1").RegionCd = " ";
        var user = BuildClaimsPrincipal(1, Permission.JUDICIAL_LISTING_ACTIVITY_REGION);

        _mockLocationService.Setup(l => l.GetLocations(false)).ReturnsAsync(locations);

        var result = await _userService.GetJudicialListingLocations(user);

        AssertLocationIds(result, "1");
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Once);
    }

    [Fact]
    public async Task GetJudicialListingLocations_ShouldReturnAllLocations_WhenProvincePermission()
    {
        var locations = BuildLocations();
        var user = BuildClaimsPrincipal(1, Permission.JUDICIAL_LISTING_ACTIVITY_PROVINCE);

        _mockLocationService.Setup(l => l.GetLocations(false)).ReturnsAsync(locations);

        var result = await _userService.GetJudicialListingLocations(user);

        AssertLocationIds(result, "1", "2", "3", "4");
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Once);
    }

    [Fact]
    public async Task GetJudicialListingLocations_ShouldReturnHomeLocation_WhenNoPermission()
    {
        var locations = BuildLocations();
        var user = BuildClaimsPrincipal(1);

        _mockLocationService.Setup(l => l.GetLocations(false)).ReturnsAsync(locations);

        var result = await _userService.GetJudicialListingLocations(user);

        AssertLocationIds(result, "1");
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Once);
    }

    [Fact]
    public async Task GetRotaAdminLocations_ShouldReturnEmpty_WhenHomeLocationMissing()
    {
        var user = BuildClaimsPrincipal(null, Permission.ROTA_ADMIN_PROVINCE);

        var result = await _userService.GetRotaAdminLocations(user);

        Assert.Empty(result);
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Never);
    }

    [Fact]
    public async Task GetRotaAdminLocations_ShouldReturnRegionLocations_WhenRegionPermission()
    {
        var locations = BuildLocations();
        var user = BuildClaimsPrincipal(1, Permission.ROTA_ADMIN_REGION);

        _mockLocationService.Setup(l => l.GetLocations(false)).ReturnsAsync(locations);

        var result = await _userService.GetRotaAdminLocations(user);

        AssertLocationIds(result, "1", "2");
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Once);
    }

    [Fact]
    public async Task GetRotaAdminLocations_ShouldReturnAllLocations_WhenProvincePermission()
    {
        var locations = BuildLocations();
        var user = BuildClaimsPrincipal(1, Permission.ROTA_ADMIN_PROVINCE);

        _mockLocationService.Setup(l => l.GetLocations(false)).ReturnsAsync(locations);

        var result = await _userService.GetRotaAdminLocations(user);

        AssertLocationIds(result, "1", "2", "3", "4");
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Once);
    }

    [Fact]
    public async Task GetRotaAdminLocations_ShouldReturnHomeLocation_WhenNoPermission()
    {
        var locations = BuildLocations();
        var user = BuildClaimsPrincipal(1);

        _mockLocationService.Setup(l => l.GetLocations(false)).ReturnsAsync(locations);

        var result = await _userService.GetRotaAdminLocations(user);

        AssertLocationIds(result, "1");
        _mockLocationService.Verify(l => l.GetLocations(false), Times.Once);
    }

    [Fact]
    public async Task MarkReleaseNotesViewedAsync_ShouldReturnFailure_WhenUserIdMissing()
    {
        var result = await _userService.MarkReleaseNotesViewedAsync("", "1.0.0", DateTime.UtcNow);

        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("User ID is required.", result.Errors[0]);
    }

    [Fact]
    public async Task MarkReleaseNotesViewedAsync_ShouldReturnFailure_WhenVersionMissing()
    {
        var result = await _userService.MarkReleaseNotesViewedAsync("user-1", " ", DateTime.UtcNow);

        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("Version is required.", result.Errors[0]);
    }

    [Fact]
    public async Task MarkReleaseNotesViewedAsync_ShouldReturnFailure_WhenUserNotFound()
    {
        _mockUserRepo.Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ReturnsAsync((User)null);

        var result = await _userService.MarkReleaseNotesViewedAsync("user-1", "1.0.0", DateTime.UtcNow);

        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("User not found.", result.Errors[0]);
        _mockUserRepo.Verify(r => r.GetByIdAsync("user-1"), Times.Once);
        _mockUserRepo.Verify(r => r.UpdateAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task MarkReleaseNotesViewedAsync_ShouldUpdateReleaseNotes_WhenUserExists()
    {
        var user = new User
        {
            Id = "user-1",
            Email = _faker.Internet.Email(),
            ReleaseNotes = null,
            FirstName = "first",
            LastName = "last"
        };

        _mockUserRepo.Setup(r => r.GetByIdAsync(user.Id)).ReturnsAsync(user);
        _mockUserRepo.Setup(r => r.UpdateAsync(It.IsAny<User>())).Returns(Task.CompletedTask);

        var viewedAt = DateTime.UtcNow;
        var result = await _userService.MarkReleaseNotesViewedAsync(user.Id, "2.0.0", viewedAt);

        Assert.True(result.Succeeded);
        Assert.NotNull(user.ReleaseNotes);
        Assert.Equal("2.0.0", user.ReleaseNotes.LastViewedVersion);
        Assert.Equal(viewedAt, user.ReleaseNotes.LastViewedAt);
        _mockUserRepo.Verify(r => r.UpdateAsync(It.IsAny<User>()), Times.Once);
    }

    [Fact]
    public async Task MarkReleaseNotesViewedAsync_ShouldReturnFailure_WhenExceptionThrown()
    {
        _mockUserRepo.Setup(r => r.GetByIdAsync(It.IsAny<string>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        var result = await _userService.MarkReleaseNotesViewedAsync("user-1", "1.0.0", DateTime.UtcNow);

        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("Error updating release notes.", result.Errors[0]);
        _mockUserRepo.Verify(r => r.UpdateAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task GetWithPermissions_ShouldPopulateRolesFromGroup_WhenUserHasNoRoleIds()
    {
        var groupRoleId = ObjectId.GenerateNewId().ToString();
        var roleName = _faker.Lorem.Word();

        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([
                new() {
                Id = ObjectId.GenerateNewId().ToString(),
                FirstName = _faker.Person.FirstName,
                LastName = _faker.Person.LastName,
                Email = _faker.Internet.Email(),
                GroupIds = [ObjectId.GenerateNewId().ToString()],
                RoleIds = []
            }
            ]);
        _mockGroupRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()))
            .ReturnsAsync([
                new() {
                Id = ObjectId.GenerateNewId().ToString(),
                Name = _faker.Lorem.Word(),
                Description = _faker.Lorem.Paragraph(),
                RoleIds = [groupRoleId]
            }
            ]);
        _mockRoleRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Role, bool>>>()))
            .ReturnsAsync([
                new() {
                Id = groupRoleId,
                Name = roleName,
                Description = _faker.Lorem.Paragraph()
            }
            ]);

        var result = await _userService.GetWithPermissionsAsync(_faker.Internet.Email());

        Assert.NotNull(result);
        Assert.Contains(roleName, result.Roles);
        Assert.Contains(groupRoleId, result.RoleIds);
    }

    [Fact]
    public async Task GetWithPermissions_ShouldDeduplicateRoleIds_WhenUserAndGroupShareSameRoleId()
    {
        var sharedRoleId = ObjectId.GenerateNewId().ToString();

        _mockUserRepo
            .Setup(u => u.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([
                new() {
                Id = ObjectId.GenerateNewId().ToString(),
                FirstName = _faker.Person.FirstName,
                LastName = _faker.Person.LastName,
                Email = _faker.Internet.Email(),
                GroupIds = [ObjectId.GenerateNewId().ToString()],
                RoleIds = [sharedRoleId.ToUpperInvariant()]
            }
            ]);
        _mockGroupRepo
            .Setup(g => g.FindAsync(It.IsAny<Expression<Func<Group, bool>>>()))
            .ReturnsAsync([
                new() {
                Id = ObjectId.GenerateNewId().ToString(),
                Name = _faker.Lorem.Word(),
                Description = _faker.Lorem.Paragraph(),
                RoleIds = [sharedRoleId.ToLowerInvariant()]
            }
            ]);
        _mockRoleRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<Role, bool>>>()))
            .ReturnsAsync([]);

        var result = await _userService.GetWithPermissionsAsync(_faker.Internet.Email());

        Assert.NotNull(result);
        Assert.Single(result.RoleIds);
    }

    [Fact]
    public async Task UploadSignatureAsync_ShouldReturnSuccess_AndSetSignature()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);
        var content = new byte[] { 10, 20, 30 };
        var user = new User
        {
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = _faker.Person.Email,
        };

        _mockUserRepo.Setup(r => r.GetByIdAsync(fakeId)).ReturnsAsync(user);
        _mockUserRepo.Setup(r => r.UpdateAsync(It.IsAny<User>())).Returns(Task.CompletedTask);

        var result = await _userService.UploadSignatureAsync(fakeId, content, "image/png");

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.Equal(content, user.Signature);
        Assert.Equal("image/png", user.SignatureContentType);
        _mockUserRepo.Verify(r => r.GetByIdAsync(fakeId), Times.Once);
        _mockUserRepo.Verify(r => r.UpdateAsync(user), Times.Once);
    }

    [Fact]
    public async Task UploadSignatureAsync_ShouldReturnFailure_WhenUserNotFound()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);

        _mockUserRepo.Setup(r => r.GetByIdAsync(fakeId)).ReturnsAsync((User)null);

        var result = await _userService.UploadSignatureAsync(fakeId, [1, 2, 3, 4], "image/png");

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("User not found.", result.Errors[0]);
        _mockUserRepo.Verify(r => r.GetByIdAsync(fakeId), Times.Once);
        _mockUserRepo.Verify(r => r.UpdateAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task UploadSignatureAsync_ShouldReturnFailure_WhenExceptionIsThrown()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);
        var user = new User
        {
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = _faker.Person.Email,
        };

        _mockUserRepo.Setup(r => r.GetByIdAsync(fakeId)).ReturnsAsync(user);
        _mockUserRepo.Setup(r => r.UpdateAsync(It.IsAny<User>())).ThrowsAsync(new InvalidOperationException());

        var result = await _userService.UploadSignatureAsync(fakeId, [1, 2, 3, 4], "image/png");

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("Error uploading signature.", result.Errors[0]);
        _mockUserRepo.Verify(r => r.GetByIdAsync(fakeId), Times.Once);
    }

    [Fact]
    public async Task UploadInitialsAsync_ShouldReturnSuccess_AndSetInitials()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);
        var content = new byte[] { 40, 50, 60 };
        var user = new User
        {
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = _faker.Person.Email,
        };

        _mockUserRepo.Setup(r => r.GetByIdAsync(fakeId)).ReturnsAsync(user);
        _mockUserRepo.Setup(r => r.UpdateAsync(It.IsAny<User>())).Returns(Task.CompletedTask);

        var result = await _userService.UploadInitialsAsync(fakeId, content, "image/png");

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.Equal(content, user.Initials);
        Assert.Equal("image/png", user.InitialsContentType);
        _mockUserRepo.Verify(r => r.GetByIdAsync(fakeId), Times.Once);
        _mockUserRepo.Verify(r => r.UpdateAsync(user), Times.Once);
    }

    [Fact]
    public async Task UploadInitialsAsync_ShouldReturnFailure_WhenUserNotFound()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);

        _mockUserRepo.Setup(r => r.GetByIdAsync(fakeId)).ReturnsAsync((User)null);

        var result = await _userService.UploadInitialsAsync(fakeId, [1, 2, 3, 4], "image/png");

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("User not found.", result.Errors[0]);
        _mockUserRepo.Verify(r => r.GetByIdAsync(fakeId), Times.Once);
        _mockUserRepo.Verify(r => r.UpdateAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task UploadInitialsAsync_ShouldReturnFailure_WhenExceptionIsThrown()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);
        var user = new User
        {
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = _faker.Person.Email,
        };

        _mockUserRepo.Setup(r => r.GetByIdAsync(fakeId)).ReturnsAsync(user);
        _mockUserRepo.Setup(r => r.UpdateAsync(It.IsAny<User>())).ThrowsAsync(new InvalidOperationException());

        var result = await _userService.UploadInitialsAsync(fakeId, [1, 2, 3, 4], "image/png");

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Single(result.Errors);
        Assert.Equal("Error uploading initials.", result.Errors[0]);
        _mockUserRepo.Verify(r => r.GetByIdAsync(fakeId), Times.Once);
    }

    [Fact]
    public async Task GetSignatureAsync_ShouldReturnImage_WhenSignatureExists()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);
        var judgeId = _faker.Random.Int(1, 1000);
        var content = new byte[] { 10, 20, 30 };
        var user = new User
        {
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = _faker.Person.Email,
            JudgeId = judgeId,
            Signature = content,
            SignatureContentType = "image/png",
        };

        _mockUserRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([user]);

        var result = await _userService.GetSignatureAsync(fakeId, judgeId);

        Assert.True(result.Succeeded);
        Assert.Equal(content, result.Payload.Content);
        Assert.Equal("image/png", result.Payload.ContentType);
    }

    [Fact]
    public async Task GetSignatureAsync_ShouldFallBackToOctetStream_WhenContentTypeMissing()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);
        var judgeId = _faker.Random.Int(1, 1000);
        var user = new User
        {
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = _faker.Person.Email,
            JudgeId = judgeId,
            Signature = [1, 2, 3],
            SignatureContentType = null,
        };

        _mockUserRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([user]);

        var result = await _userService.GetSignatureAsync(fakeId, judgeId);

        Assert.True(result.Succeeded);
        Assert.Equal("application/octet-stream", result.Payload.ContentType);
    }

    [Fact]
    public async Task GetSignatureAsync_ShouldReturnFailure_WhenUserNotFound()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);
        var judgeId = _faker.Random.Int(1, 1000);

        _mockUserRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([]);

        var result = await _userService.GetSignatureAsync(fakeId, judgeId);

        Assert.False(result.Succeeded);
        Assert.Equal("User not found.", result.Errors[0]);
    }

    [Fact]
    public async Task GetSignatureAsync_ShouldReturnFailure_WhenSignatureMissing()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);
        var judgeId = _faker.Random.Int(1, 1000);
        var user = new User
        {
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = _faker.Person.Email,
            JudgeId = judgeId,
            Signature = null,
        };

        _mockUserRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([user]);

        var result = await _userService.GetSignatureAsync(fakeId, judgeId);

        Assert.False(result.Succeeded);
        Assert.Equal("User does not have signature.", result.Errors[0]);
    }

    [Fact]
    public async Task GetInitialsAsync_ShouldReturnImage_WhenInitialsExists()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);
        var judgeId = _faker.Random.Int(1, 1000);
        var content = new byte[] { 40, 50, 60 };
        var user = new User
        {
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = _faker.Person.Email,
            JudgeId = judgeId,
            Initials = content,
            InitialsContentType = "image/jpeg",
        };

        _mockUserRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([user]);

        var result = await _userService.GetInitialsAsync(fakeId, judgeId);

        Assert.True(result.Succeeded);
        Assert.Equal(content, result.Payload.Content);
        Assert.Equal("image/jpeg", result.Payload.ContentType);
    }

    [Fact]
    public async Task GetInitialsAsync_ShouldReturnFailure_WhenInitialsMissing()
    {
        var fakeId = _faker.Random.AlphaNumeric(10);
        var judgeId = _faker.Random.Int(1, 1000);
        var user = new User
        {
            FirstName = _faker.Person.FirstName,
            LastName = _faker.Person.LastName,
            Email = _faker.Person.Email,
            JudgeId = judgeId,
            Initials = null,
        };

        _mockUserRepo
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<User, bool>>>()))
            .ReturnsAsync([user]);

        var result = await _userService.GetInitialsAsync(fakeId, judgeId);

        Assert.False(result.Succeeded);
        Assert.Equal("User does not have initials.", result.Errors[0]);
    }
}
