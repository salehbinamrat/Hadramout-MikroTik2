using Hadramout.Core;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class VoucherLifecycleStateTests
{
    [Fact]
    public void OfflineActiveVoucherIsNeverClassifiedAsExpired()
    {
        VoucherClassification state = VoucherClassification.Classify(
            username: "card-1001",
            backend: BackendKind.Hotspot,
            isConfirmedOnRouter: true,
            querySucceeded: true,
            isDisabled: false,
            isOnline: false,
            hasStartedUsage: true,
            isValidityExpired: false,
            isDataDepleted: false,
            isTimeDepleted: false);

        Assert.Equal(VoucherUsageState.Active, state.Usage);
        Assert.Equal(VoucherConnectionState.Offline, state.Connection);
        Assert.Equal(VoucherSaleState.Unsold, state.Sale);
        Assert.True(state.CanPrintAsOperational);
        Assert.False(state.RequiresReprintAuthorization);
    }

    [Fact]
    public void FailedRouterQueryYieldsQueryUnavailableAndBlocksOperationalPrint()
    {
        VoucherClassification state = VoucherClassification.Classify(
            username: "card-1002",
            backend: BackendKind.UserManager6,
            isConfirmedOnRouter: true,
            querySucceeded: false,
            isDisabled: false,
            isOnline: false,
            hasStartedUsage: false,
            isValidityExpired: false,
            isDataDepleted: false,
            isTimeDepleted: false);

        Assert.Equal(VoucherUsageState.QueryUnavailable, state.Usage);
        Assert.Equal(VoucherConnectionState.Unknown, state.Connection);
        Assert.False(state.CanPrintAsOperational);
    }

    [Fact]
    public void UnconfirmedVoucherCannotBePrintedOrSold()
    {
        VoucherClassification state = VoucherClassification.Classify(
            username: "card-1003",
            backend: BackendKind.UserManager7,
            isConfirmedOnRouter: false,
            querySucceeded: true,
            isDisabled: false,
            isOnline: false,
            hasStartedUsage: false,
            isValidityExpired: false,
            isDataDepleted: false,
            isTimeDepleted: false);

        Assert.Equal(VoucherUsageState.Unknown, state.Usage);
        Assert.False(state.CanPrintAsOperational);
        Assert.False(state.CanBeSold);
    }

    [Fact]
    public void ExpiredDepletedAndDisabledVouchersCannotBePrintedAsOperational()
    {
        VoucherClassification expired = VoucherClassification.Classify(
            "card-exp", BackendKind.Hotspot, true, true, false, false, true, true, false, false);
        VoucherClassification depleted = VoucherClassification.Classify(
            "card-dep", BackendKind.Hotspot, true, true, false, false, true, false, true, false);
        VoucherClassification disabled = VoucherClassification.Classify(
            "card-dis", BackendKind.Hotspot, true, true, true, false, false, false, false, false);

        Assert.Equal(VoucherUsageState.ExpiredValidity, expired.Usage);
        Assert.False(expired.CanPrintAsOperational);

        Assert.Equal(VoucherUsageState.DepletedData, depleted.Usage);
        Assert.False(depleted.CanPrintAsOperational);

        Assert.Equal(VoucherUsageState.AdministrativelyDisabled, disabled.Usage);
        Assert.False(disabled.CanPrintAsOperational);
    }

    [Fact]
    public void AlreadyPrintedVoucherRequiresReprintAuthorization()
    {
        VoucherClassification printed = VoucherClassification.Classify(
            username: "card-1004",
            backend: BackendKind.Hotspot,
            isConfirmedOnRouter: true,
            querySucceeded: true,
            isDisabled: false,
            isOnline: false,
            hasStartedUsage: false,
            isValidityExpired: false,
            isDataDepleted: false,
            isTimeDepleted: false,
            print: VoucherPrintState.Printed);

        Assert.True(printed.CanPrintAsOperational);
        Assert.True(printed.RequiresReprintAuthorization);
    }
}
