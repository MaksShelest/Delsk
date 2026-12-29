using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.BillingE3Tests;

namespace Simulation.Tests;

public class BillingBoundaryE3Tests
{
    [Fact]
    public void OpenAndPaidHistoryKeepsPageOrderUnreadAndDebtAfterReload()
    {
        var s = new GameSession(new(Prepared()));
        var first = Invoice(s);
        StorageC1Tests.Move(s, new(6,1));
        s.AdvanceTo((s.Engine.Tick / 120 + 1) * 120);

        void Check()
        {
            var rows = s.Engine.InspectBilling()!.Invoices.Where(i => i.Payer.Value == 1).Reverse().ToArray();
            Assert.True(rows.Length >= 2);
            var view = s.Engine.AccountOf(new(1), count: 1);
            Assert.Equal(rows[0], Assert.Single(view.Invoices));
            Assert.Equal(rows[1], Assert.Single(s.Engine.AccountOf(new(1), count: 1, invoiceOffset: 1).Invoices));
            Assert.Empty(s.Engine.AccountOf(new(1), invoiceOffset: int.MaxValue).Invoices);
            Assert.Equal(rows.Length, view.InvoiceCount);
            Assert.Equal(rows.Count(i => !i.Viewed), view.UnreadCount);
            Assert.Equal(rows.Sum(i => i.Remaining), view.DebtMinor);
        }

        Check();
        Step(s, new(ActionKind.PayInvoice, OfferId: first.Id, Quantity: 1));
        Step(s, new(ActionKind.ViewInvoice, OfferId: first.Id));
        Check();
        s = CheckpointStore.Decode(CheckpointStore.Encode(s));
        Check();
        Step(s, new(ActionKind.SetAutoPay, Enabled: true));
        Assert.Equal(0, s.Engine.AccountOf(new(1)).DebtMinor);
        Check();
        Exact(s, "paid-history");
    }

    [Theory][InlineData(1000)][InlineData(1001)]public void PaymentOnGraceOrPenaltyTickRunsBeforeInterest(int after)
    {
        var s=new GameSession(new(Prepared()));var invoice=Invoice(s);s.AdvanceTo(invoice.CreatedTick+after-1);
        Step(s,new(ActionKind.PayInvoice,OfferId:invoice.Id));var paid=s.Engine.InspectBilling()!.Invoices.Single(i=>i.Id==invoice.Id);
        Assert.Equal(0,paid.Remaining);Assert.Equal(0,paid.PenaltyMinor);Exact(s,"boundary-"+after);
    }
}
