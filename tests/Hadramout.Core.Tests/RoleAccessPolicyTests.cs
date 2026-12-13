using Hadramout.Core;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class RoleAccessPolicyTests
{
    [Fact]
    public void ReadOnlyRoleHasNoWritePermissionsAndFailsClosed()
    {
        Assert.False(RoleAccessPolicy.HasPermission(UserRole.ReadOnly, AppPermission.CreateVouchers));
        Assert.False(RoleAccessPolicy.HasPermission(UserRole.ReadOnly, AppPermission.ManageSales));
        Assert.Throws<UnauthorizedAccessException>(() =>
            RoleAccessPolicy.RequirePermission(UserRole.ReadOnly, AppPermission.DeleteVouchers, "DeleteVoucher"));
    }

    [Fact]
    public void SalesClerkCanSellAndPrintButCannotManageRoutersOrAccounting()
    {
        Assert.True(RoleAccessPolicy.HasPermission(UserRole.SalesClerk, AppPermission.ManageSales));
        Assert.True(RoleAccessPolicy.HasPermission(UserRole.SalesClerk, AppPermission.PrintVouchers));
        Assert.False(RoleAccessPolicy.HasPermission(UserRole.SalesClerk, AppPermission.ManageRouters));
        Assert.False(RoleAccessPolicy.HasPermission(UserRole.SalesClerk, AppPermission.ManageAccounting));
    }

    [Fact]
    public void SystemAdminHasAllPermissionsIncludingBackupAndRestore()
    {
        RoleAccessPolicy.RequirePermission(UserRole.SystemAdmin, AppPermission.BackupAndRestore, "Backup");
        RoleAccessPolicy.RequirePermission(UserRole.SystemAdmin, AppPermission.ManageSystemSettings, "Settings");
        RoleAccessPolicy.RequirePermission(UserRole.SystemAdmin, AppPermission.ManageRouters, "Routers");
    }
}
