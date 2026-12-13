namespace Hadramout.Core;

public enum UserRole
{
    ReadOnly = 0,
    Distributor = 1,
    SalesClerk = 2,
    Accountant = 3,
    NetworkManager = 4,
    SystemAdmin = 5
}

[Flags]
public enum AppPermission
{
    None = 0,
    ManageRouters = 1 << 0,
    CreateVouchers = 1 << 1,
    DeleteVouchers = 1 << 2,
    PrintVouchers = 1 << 3,
    ManageSales = 1 << 4,
    ManageAccounting = 1 << 5,
    ExportData = 1 << 6,
    ManageSystemSettings = 1 << 7,
    BackupAndRestore = 1 << 8
}

/// <summary>
/// Fail-closed execution-layer RBAC policy. UI hiding is never treated as a security boundary.
/// </summary>
public static class RoleAccessPolicy
{
    public static AppPermission GetPermissions(UserRole role) => role switch
    {
        UserRole.SystemAdmin =>
            AppPermission.ManageRouters |
            AppPermission.CreateVouchers |
            AppPermission.DeleteVouchers |
            AppPermission.PrintVouchers |
            AppPermission.ManageSales |
            AppPermission.ManageAccounting |
            AppPermission.ExportData |
            AppPermission.ManageSystemSettings |
            AppPermission.BackupAndRestore,

        UserRole.NetworkManager =>
            AppPermission.ManageRouters |
            AppPermission.CreateVouchers |
            AppPermission.DeleteVouchers |
            AppPermission.PrintVouchers |
            AppPermission.ExportData,

        UserRole.SalesClerk =>
            AppPermission.PrintVouchers |
            AppPermission.ManageSales,

        UserRole.Accountant =>
            AppPermission.ManageAccounting |
            AppPermission.ExportData,

        UserRole.Distributor =>
            AppPermission.ManageSales,

        UserRole.ReadOnly =>
            AppPermission.None,

        _ => AppPermission.None
    };

    public static bool HasPermission(UserRole role, AppPermission required)
    {
        if (!Enum.IsDefined(role)) return false;
        if (required == AppPermission.None)
        {
            return true;
        }

        AppPermission granted = GetPermissions(role);
        return (granted & required) == required;
    }

    public static void RequirePermission(UserRole role, AppPermission required, string operationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);

        if (!HasPermission(role, required))
        {
            throw new UnauthorizedAccessException(
                $"Role '{role}' is not authorized to perform '{operationName}' (requires '{required}').");
        }
    }
}
