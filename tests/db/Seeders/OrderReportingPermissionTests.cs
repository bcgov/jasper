using System.Collections.Generic;
using System.Reflection;
using Scv.Db.Models;
using Scv.Db.Seeders;
using Xunit;

namespace tests.db.Seeders;

public sealed class OrderReportingPermissionTests
{
    [Theory]
    [InlineData(Permission.SEARCH_ORDERS, "Search Orders", false)]
    [InlineData(Permission.EXPORT_ORDERS, "Export Orders", false)]
    [InlineData(Permission.VIEW_ORDER_ADMIN_DETAILS, "View Order Administrative Details", true)]
    [InlineData(Permission.REASSIGN_ORDERS, "Reassign Orders", false)]
    [InlineData(Permission.DELETE_ORDERS, "Delete Orders", false)]
    public void PermissionIsActiveAndSeededForExpectedRoles(string code, string name, bool assignedToDeveloper)
    {
        var permission = Assert.Single(Permission.ALL_PERMISIONS, permission => permission.Code == code);
        Assert.True(permission.IsActive);
        Assert.Equal(name, permission.Name);
        Assert.False(string.IsNullOrWhiteSpace(permission.Description));

        Assert.Contains(code, GetRolePermissions("GetAdminPermissions"));
        Assert.Equal(assignedToDeveloper, GetRolePermissions("GetDeveloperPermissions").Contains(code));
        foreach (var roleMethod in new[] { "GetTrainerPermissions", "GetPOManagerPermissions", "GetOCJServiceDeskPermissions",
            "GetJudgePermissions", "GetRAJPermissions", "GetACJPermissions" })
        {
            Assert.DoesNotContain(code, GetRolePermissions(roleMethod));
        }
    }

    private static List<string> GetRolePermissions(string methodName)
    {
        var method = typeof(RoleSeeder).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return Assert.IsType<List<string>>(method.Invoke(null, null));
    }
}
