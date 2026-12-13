using Hadramout.Core;
using Microsoft.Data.Sqlite;

namespace Hadramout.Desktop.Mvvm;

/// <summary>
/// Central composition root registering all Desktop ViewModels and shared services in DesktopServiceContainer.
/// </summary>
public static class DesktopBootstrap
{
    public static DesktopServiceContainer CreateContainer(
        Func<SqliteConnection> openConnection,
        Func<string> getDatabasePath,
        Func<CancellationToken, Task<IReadOnlyList<RouterHealthSnapshot>>> pollRoutersAsync)
    {
        ArgumentNullException.ThrowIfNull(openConnection);
        ArgumentNullException.ThrowIfNull(getDatabasePath);
        ArgumentNullException.ThrowIfNull(pollRoutersAsync);

        var container = new DesktopServiceContainer();
        container.RegisterSingleton(new WorkspaceShellViewModel());
        container.RegisterSingleton(c => new SalesAndAccountingViewModel(openConnection, () => c.Resolve<SettingsAndOperatorsViewModel>().OperatorSession));
        container.RegisterSingleton(c => new ReportsViewModel(openConnection, () => c.Resolve<SettingsAndOperatorsViewModel>().OperatorSession));
        container.RegisterSingleton(_ => new SettingsAndOperatorsViewModel(openConnection, getDatabasePath));
        container.RegisterSingleton(_ => new ChunkedBatchViewModel(openConnection));
        container.RegisterSingleton(_ => new MultiRouterMonitorViewModel(pollRoutersAsync));
        return container;
    }
}
