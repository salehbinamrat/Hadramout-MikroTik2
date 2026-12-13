using Hadramout.Core;
using Hadramout.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Hadramout.Desktop.Mvvm;

/// <summary>
/// ViewModel for UI-12 (Sales, Distributors, and Accounting) backed by atomic SQLite CommercialAccountingStore.
/// Authenticated cashbox reads; operational sales remain gated until current RouterOS verification is integrated.
/// </summary>
public sealed class SalesAndAccountingViewModel : ObservableObject, IDisposable
{
    private readonly Func<SqliteConnection> openConnection;
    private readonly Func<AuthenticatedOperatorSession?> getOperatorSession;
    private string currencyCode = "YER";
    private CashBoxSummary? cashBox;
    private string statusMessage = "جاهز.";
    private bool isBusy;

    public SalesAndAccountingViewModel(Func<SqliteConnection> openConnection, Func<AuthenticatedOperatorSession?> getOperatorSession)
    {
        ArgumentNullException.ThrowIfNull(openConnection);
        this.openConnection = openConnection;
        this.getOperatorSession = getOperatorSession ?? throw new ArgumentNullException(nameof(getOperatorSession));
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, onError: HandleError);
    }

    public string CurrencyCode
    {
        get => currencyCode;
        set => SetProperty(ref currencyCode, value);
    }

    public CashBoxSummary? CashBox
    {
        get => cashBox;
        private set => SetProperty(ref cashBox, value);
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    public bool IsBusy
    {
        get => isBusy;
        private set => SetProperty(ref isBusy, value);
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IsBusy = true;
        try
        {
            CashBox = null;
            var session = getOperatorSession() ?? throw new UnauthorizedAccessException("Local operator sign-in required.");
            string currency = CurrencyCode;
            CashBoxSummary summary = await Task.Run(() =>
            {
                using SqliteConnection connection = openConnection();
                return CommercialAccountingStore.ReadAuthorizedCashBox(connection, session, currency);
            }, cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(session, getOperatorSession())) throw new UnauthorizedAccessException("Operator session changed.");

            CashBox = summary;
            StatusMessage = $"صافي الصندوق ({summary.CurrencyCode}): {summary.NetBalance:0.00}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public Task<SaleRecord> RecordVoucherSaleAsync(
        Guid operatorId, Guid voucherId, PaymentMethod paymentMethod, decimal grossAmount,
        decimal discountAmount = 0m, Guid? distributorId = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromException<SaleRecord>(new InvalidOperationException(
            "Operational sales remain blocked until trusted current activation/usage verification is integrated."));
    }

    private void HandleError(Exception ex) => StatusMessage = "تعذر تحديث بيانات المبيعات والمحاسبة: " + ex.Message;

    public void Dispose() => RefreshCommand.Dispose();
}
