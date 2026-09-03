using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Infrastructure.Database;

namespace Rpom.Application.Tests.Database;

public sealed class BillingDocumentMigrationTests
{
    [Fact]
    public void Migration_backfills_open_ticket_aggregate_vat_components()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=script_only;Username=script_only;Password=script_only",
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        using var db = new ApplicationDbContext(options);
        IMigrator migrator = db.Database.GetService<IMigrator>();

        string script = migrator.GenerateScript(
            "20260831004910_WidenDisplayOrderToBigint",
            "20260902175145_AddBillingDocumentVatComponents",
            MigrationsSqlGenerationOptions.Idempotent);

        script.Should().Contain("UPDATE public.ticket_item_sums AS sums");
        script.Should().Contain("SUM(item.vat_item_amount)");
        script.Should().Contain("SUM(item.vat_sc_amount)");
        script.Should().Contain("item.status <> 'CANCELLED'");
        script.Should().Contain("WITH ticket_deltas AS");
        script.Should().Contain("ROW_NUMBER() OVER");
        script.Should().Contain("UPDATE public.order_items AS carrier");
        script.Should().Contain("carrier.vat_sc_amount + allocation.amount");
        script.Should().Contain("UPDATE public.tickets AS ticket");
        script.Should().Contain("ticket.status = 'OPEN'");
        script.Should().Contain("refund_amount = GREATEST(0, ticket.paid_amount - totals.total_amount)");
    }
}
