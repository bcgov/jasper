using System.Collections.Generic;
using System.Reflection;
using Scv.Db.Models;
using Scv.Db.Seeders;
using Xunit;

namespace tests.db.Seeders;

public sealed class OrderReportingPermissionTests
{
    [Theory]
    [InlineData(Permission.SEARCH_ORDERS, "Search Orders")]
    [InlineData(Permission.EXPORT_ORDERS, "Export Orders")]
    public void PermissionIsActiveAndSeededForAdminOnly(string code, string name)
    {
        var permission = Assert.Single(Permission.ALL_PERMISIONS, permission => permission.Code == code);
        Assert.True(permission.IsActive);
        Assert.Equal(name, permission.Name);
        Assert.False(string.IsNullOrWhiteSpace(permission.Description));

        Assert.Contains(code, GetRolePermissions("GetAdminPermissions"));
        foreach (var roleMethod in new[] { "GetTrainerPermissions", "GetPOManagerPermissions", "GetOCJServiceDeskPermissions",
            "GetJudgePermissions", "GetRAJPermissions", "GetACJPermissions", "GetDeveloperPermissions" })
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
