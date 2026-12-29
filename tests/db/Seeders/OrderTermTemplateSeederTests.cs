using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Scv.Db.Contexts;
using Scv.Db.Models;
using Scv.Db.Seeders;
using Xunit;

namespace tests.db.Seeders;

public class OrderTermTemplateSeederTests
{
    private readonly OrderTermTemplateSeeder _seeder = new(NullLogger<OrderTermTemplateSeeder>.Instance);

    [Fact]
    public async Task SeedAsync_InitializesEmptyCollectionAndLeavesSeededRecordsUntouchedOnRestart()
    {
        var options = CreateOptions();
        string[] initialIds;
        await using (var context = new SeedTestContext(options))
        {
            await _seeder.SeedAsync(context);

            var templates = await context.OrderTermTemplates.AsNoTracking().ToListAsync();
            Assert.Equal(36, templates.Count);
            Assert.Equal(36, templates.Select(template => template.TermCode).Distinct().Count());
            Assert.All(templates, template =>
            {
                Assert.Equal(new DateOnly(2026, 12, 17), template.EffectiveDate);
                Assert.Null(template.ExpiryDate);
            });
            var longRemoteTerm = Assert.Single(templates, template => template.TermCode == "D23B");
            Assert.Contains("</font></div>\r\n\r\n<div>&nbsp;</div>\r\n\r\n", longRemoteTerm.TermText);
            Assert.EndsWith(
                "<em>N.B. If the application is to attend a <strong>trial</strong> remotely consider whether application should be before the trial judge (JCM can assign and then application given to that judge)</em></font></div>",
                longRemoteTerm.TermText);
            var urgentTerm = Assert.Single(templates, template => template.TermCode == "D80");
            Assert.Contains("\u201CEarly Resolution Requirements\u201D", urgentTerm.TermText);
            Assert.Contains("<ol>\r\n <li>", urgentTerm.TermText);
            Assert.Contains("&nbsp;[Optional] ", urgentTerm.TermText);
            initialIds = templates.Select(template => template.Id).Order(StringComparer.Ordinal).ToArray();
        }

        await using var restarted = new SeedTestContext(options);
        await _seeder.SeedAsync(restarted);

        var existingIds = await restarted.OrderTermTemplates.Select(template => template.Id).ToListAsync();
        Assert.Equal(initialIds, existingIds.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeedAsync_LeavesPartialCollectionAndAdministrativeEditsUntouched(bool expired)
    {
        var options = CreateOptions();
        var expiry = expired ? new DateOnly(2000, 1, 2) : (DateOnly?)null;
        var edited = new OrderTermTemplate
        {
            TermCode = "D01",
            TermPart = "Edited part",
            TermTopic = "Edited topic",
            TermTitle = "Edited title",
            TermText = "<div>Edited</div>\r\n",
            EffectiveDate = new DateOnly(2000, 1, 1),
            ExpiryDate = expiry
        };
        await using (var context = new SeedTestContext(options))
        {
            context.OrderTermTemplates.Add(edited);
            await context.SaveChangesAsync();
        }

        await using var restarted = new SeedTestContext(options);
        await _seeder.SeedAsync(restarted);

        var template = await restarted.OrderTermTemplates.SingleAsync();
        Assert.Equal(edited.Id, template.Id);
        Assert.Equal(edited.TermCode, template.TermCode);
        Assert.Equal(edited.TermPart, template.TermPart);
        Assert.Equal(edited.TermTopic, template.TermTopic);
        Assert.Equal(edited.TermTitle, template.TermTitle);
        Assert.Equal(edited.TermText, template.TermText);
        Assert.Equal(edited.EffectiveDate, template.EffectiveDate);
        Assert.Equal(expiry, template.ExpiryDate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeedAsync_InitializesPermissionForOnlyDeveloperIncludingExistingRole(bool existingDeveloper)
    {
        var options = CreateOptions();
        var developer = new Role { Name = Role.DEVELOPER, Description = "Existing Developer" };
        if (existingDeveloper)
        {
            await using var existing = new SeedTestContext(options);
            existing.Roles.Add(developer);
            await existing.SaveChangesAsync();
        }

        await using var context = new SeedTestContext(options);
        await new PermissionSeeder(NullLogger<PermissionSeeder>.Instance).SeedAsync(context);
        await new RoleSeeder(NullLogger<RoleSeeder>.Instance).SeedAsync(context);

        var permission = await context.Permissions.SingleAsync(permission =>
            permission.Code == Permission.USE_FAMILY_DESK_ORDER_EDITOR && permission.IsActive);
        var roles = await context.Roles.ToListAsync();
        Assert.Contains(roles, role => role.Name == Role.JUDGE);
        var assignedRole = Assert.Single(roles, role => role.PermissionIds.Contains(permission.Id));
        Assert.Equal(Role.DEVELOPER, assignedRole.Name);
        if (existingDeveloper)
        {
            Assert.Equal(developer.Id, assignedRole.Id);
        }
    }

    private static DbContextOptions<JasperDbContext> CreateOptions() =>
        new DbContextOptionsBuilder<JasperDbContext>()
            .UseInMemoryDatabase($"order-term-template-seed-{Guid.NewGuid():N}")
            .Options;

    private sealed class SeedTestContext(DbContextOptions<JasperDbContext> options) : JasperDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            foreach (var type in modelBuilder.Model.GetEntityTypes().Select(entity => entity.ClrType).Distinct().ToList())
            {
                if (type != typeof(OrderTermTemplate) && type != typeof(Permission) && type != typeof(Role))
                {
                    modelBuilder.Ignore(type);
                }
            }
        }
    }
}
