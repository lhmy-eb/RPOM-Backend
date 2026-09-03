using FluentAssertions;
using Npgsql;
using Rpom.Infrastructure.Database.Migrations;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Database;

public sealed class BillingDocumentVatBackfillSqlTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("postgres:17-alpine").Build();

    public Task InitializeAsync() => _db.StartAsync();

    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    [Fact]
    public async Task BackfillAllocatesSeveralUnitsToOneCarrierAndSynchronizesHeader()
    {
        await using var connection = new NpgsqlConnection(_db.GetConnectionString());
        await connection.OpenAsync();

        await ExecuteAsync(connection,
            """
            CREATE TABLE public.tickets (
                id bigint PRIMARY KEY,
                status text NOT NULL,
                service_charge_vat_percent numeric(5,2) NOT NULL,
                vat_amount numeric(18,2) NOT NULL,
                total_amount numeric(18,2) NOT NULL,
                subtotal numeric(18,2) NOT NULL,
                discount_amount numeric(18,2) NOT NULL,
                service_charge_amount numeric(18,2) NOT NULL,
                rounding_adjustment numeric(18,2) NOT NULL,
                paid_amount numeric(18,2) NOT NULL,
                refund_amount numeric(18,2) NOT NULL
            );
            CREATE TABLE public.rounding_configs (
                key_code text PRIMARY KEY,
                digits smallint NOT NULL
            );
            CREATE TABLE public.order_items (
                id bigint PRIMARY KEY,
                ticket_id bigint NOT NULL,
                status text NOT NULL,
                quantity numeric(12,3) NOT NULL,
                service_charge_amount numeric(18,2) NOT NULL,
                vat_sc_amount numeric(18,2) NOT NULL,
                vat_amount numeric(18,2) NOT NULL,
                line_total numeric(18,2) NOT NULL
            );
            INSERT INTO public.tickets
                (id, status, service_charge_vat_percent, vat_amount, total_amount,
                 subtotal, discount_amount, service_charge_amount, rounding_adjustment,
                 paid_amount, refund_amount)
            VALUES (1, 'OPEN', 8, 40, 490, 0, 0, 450, 0, 500, 10);
            INSERT INTO public.order_items
                (id, ticket_id, status, quantity, service_charge_amount, vat_sc_amount, vat_amount, line_total)
            VALUES (1, 1, 'DONE', 1, 500, 40, 40, 540);
            INSERT INTO public.order_items
                (id, ticket_id, status, quantity, service_charge_amount, vat_sc_amount, vat_amount, line_total)
            SELECT id, 1, 'DONE', -1, -5, 0, 0, -5
            FROM generate_series(2, 11) AS id;
            INSERT INTO public.tickets
                (id, status, service_charge_vat_percent, vat_amount, total_amount,
                 subtotal, discount_amount, service_charge_amount, rounding_adjustment,
                 paid_amount, refund_amount)
            VALUES (2, 'OPEN', 8, 0.4, 6.6, 0, 0, 6.2, 0, 0, 0);
            INSERT INTO public.order_items
                (id, ticket_id, status, quantity, service_charge_amount, vat_sc_amount, vat_amount, line_total)
            VALUES
                (20, 2, 'DONE', 1, 3.1, 0.2, 0.2, 3.3),
                (21, 2, 'DONE', 1, 3.1, 0.2, 0.2, 3.3);
            INSERT INTO public.rounding_configs (key_code, digits)
            VALUES
                ('I_ROUNDTICKETVAT', 0),
                ('I_ROUNDTICKETTOTAL', 0),
                ('I_ROUNDTICKETADJUST', 2);
            """);

        await ExecuteAsync(connection, BillingDocumentVatBackfillSql.AllocateServiceChargeVat);
        await ExecuteAsync(connection, BillingDocumentVatBackfillSql.SynchronizeTicketHeaders);

        await using var command = new NpgsqlCommand(
            """
            SELECT
                (SELECT vat_sc_amount FROM public.order_items WHERE id = 1),
                (SELECT SUM(vat_sc_amount) FROM public.order_items WHERE ticket_id = 1),
                vat_amount,
                total_amount,
                refund_amount,
                (SELECT MIN(vat_sc_amount) FROM public.order_items WHERE ticket_id = 2),
                (SELECT SUM(vat_sc_amount) FROM public.order_items WHERE ticket_id = 2),
                (SELECT vat_amount FROM public.tickets WHERE id = 2),
                (SELECT total_amount FROM public.tickets WHERE id = 2),
                (SELECT rounding_adjustment FROM public.tickets WHERE id = 2)
            FROM public.tickets
            WHERE id = 1;
            """, connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        reader.GetDecimal(0).Should().Be(36m);
        reader.GetDecimal(1).Should().Be(36m);
        reader.GetDecimal(2).Should().Be(36m);
        reader.GetDecimal(3).Should().Be(486m);
        reader.GetDecimal(4).Should().Be(14m);
        reader.GetDecimal(5).Should().Be(0m);
        reader.GetDecimal(6).Should().Be(0m);
        reader.GetDecimal(7).Should().Be(0m);
        reader.GetDecimal(8).Should().Be(6m);
        reader.GetDecimal(9).Should().Be(-0.2m);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
