using FluentAssertions;
using Rpom.Domain.Sales;

namespace Rpom.Domain.Tests.Sales;

public class EInvoiceTests
{
    [Fact]
    public void NewEInvoice_defaults_are_pending_individual_zero_retry()
    {
        var e = new EInvoice { TicketId = 1, CustomerName = "Khách lẻ" };
        e.Status.Should().Be(EInvoiceStatus.Pending);
        e.BuyerType.Should().Be(EInvoiceBuyerType.Individual);
        e.RetryCount.Should().Be(0);
    }

    [Fact]
    public void Statuses_are_the_expected_closed_set()
    {
        EInvoiceStatus.All.Should().BeEquivalentTo(new[]
        {
            "PENDING", "PUBLISHING", "PUBLISHED", "FAILED", "CANCELLED"
        });
    }
}
