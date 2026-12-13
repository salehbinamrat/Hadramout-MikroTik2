using Hadramout.Core;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class SalesAndAccountingTests
{
    [Fact]
    public void PreventsDuplicateSaleOfSameVoucher()
    {
        var engine = new SalesLedgerEngine();
        Guid voucherId = Guid.NewGuid();

        SaleRecord sale = engine.RecordSale(
            voucherId,
            operatorName: "cashier-1",
            PaymentMethod.Cash,
            new MoneyAmount(500m, "YER"));

        Assert.Equal(500m, sale.NetAmount.Amount);
        Assert.Throws<InvalidOperationException>(() =>
            engine.RecordSale(voucherId, "cashier-2", PaymentMethod.Cash, new MoneyAmount(500m, "YER")));
    }

    [Fact]
    public void CalculatesExactDecimalCashBoxAcrossSalesRefundsAndExpenses()
    {
        var engine = new SalesLedgerEngine();
        Guid v1 = Guid.NewGuid();
        Guid v2 = Guid.NewGuid();

        engine.RecordSale(v1, "op1", PaymentMethod.Cash, new MoneyAmount(1000m, "YER"), new MoneyAmount(100m, "YER"));
        engine.RecordSale(v2, "op1", PaymentMethod.Transfer, new MoneyAmount(500m, "YER"));
        engine.RefundSale(v2, "supervisor");
        engine.RecordExpense(new MoneyAmount(250.50m, "YER"), "Printer paper roll", "accountant");

        CashBoxSummary box = engine.CalculateCashBox("YER");

        Assert.Equal("YER", box.CurrencyCode);
        Assert.Equal(1400m, box.TotalRevenue);
        Assert.Equal(500m, box.TotalRefunds);
        Assert.Equal(250.50m, box.TotalExpenses);
        Assert.Equal(649.50m, box.NetBalance);
    }

    [Fact]
    public void RejectsCurrencyMismatchWhenAddingMoney()
    {
        var yer = new MoneyAmount(1000m, "YER");
        var usd = new MoneyAmount(10m, "USD");

        Assert.Throws<InvalidOperationException>(() => yer.Add(usd));
    }
}
