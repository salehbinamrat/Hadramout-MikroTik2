namespace Hadramout.Core;

public enum VoucherUsageState
{
    Unknown = 0,
    Unused = 1,
    Active = 2,
    AdministrativelyDisabled = 3,
    ExpiredValidity = 4,
    DepletedData = 5,
    DepletedTime = 6,
    QueryUnavailable = 7
}

public enum VoucherConnectionState
{
    Unknown = 0,
    Online = 1,
    Offline = 2
}

public enum VoucherSaleState
{
    Unsold = 0,
    AllocatedToDistributor = 1,
    Sold = 2,
    Refunded = 3
}

public enum VoucherPrintState
{
    NotPrinted = 0,
    ReadyForPrint = 1,
    Printed = 2,
    Reprinted = 3
}

/// <summary>
/// Tracks voucher usage, connectivity, sale, and print states independently.
/// Offline connectivity never implies expiration, and usage never implies a sale.
/// Expired, depleted, unconfirmed, or disabled vouchers cannot be printed as operational vouchers.
/// </summary>
public sealed record VoucherClassification(
    string Username,
    BackendKind Backend,
    VoucherUsageState Usage,
    VoucherConnectionState Connection,
    VoucherSaleState Sale,
    VoucherPrintState Print,
    bool IsConfirmedOnRouter)
{
    public bool CanPrintAsOperational =>
        IsConfirmedOnRouter &&
        Usage is VoucherUsageState.Unused or VoucherUsageState.Active;

    public bool RequiresReprintAuthorization =>
        Print is VoucherPrintState.Printed or VoucherPrintState.Reprinted;

    public bool CanBeSold =>
        IsConfirmedOnRouter &&
        Sale is VoucherSaleState.Unsold or VoucherSaleState.AllocatedToDistributor &&
        Usage is VoucherUsageState.Unused or VoucherUsageState.Active;

    public static VoucherClassification Classify(
        string username,
        BackendKind backend,
        bool isConfirmedOnRouter,
        bool querySucceeded,
        bool isDisabled,
        bool isOnline,
        bool hasStartedUsage,
        bool isValidityExpired,
        bool isDataDepleted,
        bool isTimeDepleted,
        VoucherSaleState sale = VoucherSaleState.Unsold,
        VoucherPrintState print = VoucherPrintState.NotPrinted)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);

        if (!querySucceeded)
        {
            return new VoucherClassification(
                username,
                backend,
                VoucherUsageState.QueryUnavailable,
                VoucherConnectionState.Unknown,
                sale,
                print,
                isConfirmedOnRouter);
        }

        VoucherUsageState usage;
        if (!isConfirmedOnRouter)
        {
            usage = VoucherUsageState.Unknown;
        }
        else if (isDisabled)
        {
            usage = VoucherUsageState.AdministrativelyDisabled;
        }
        else if (isValidityExpired)
        {
            usage = VoucherUsageState.ExpiredValidity;
        }
        else if (isDataDepleted)
        {
            usage = VoucherUsageState.DepletedData;
        }
        else if (isTimeDepleted)
        {
            usage = VoucherUsageState.DepletedTime;
        }
        else if (hasStartedUsage || isOnline)
        {
            usage = VoucherUsageState.Active;
        }
        else
        {
            usage = VoucherUsageState.Unused;
        }

        VoucherConnectionState connection = isConfirmedOnRouter
            ? (isOnline ? VoucherConnectionState.Online : VoucherConnectionState.Offline)
            : VoucherConnectionState.Unknown;

        return new VoucherClassification(
            username,
            backend,
            usage,
            connection,
            sale,
            print,
            isConfirmedOnRouter);
    }
}
