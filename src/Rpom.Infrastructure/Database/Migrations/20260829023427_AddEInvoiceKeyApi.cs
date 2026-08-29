using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddEInvoiceKeyApi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Added nullable first: the unique index below cannot be built while every existing
            // row shares one default value.
            migrationBuilder.AddColumn<string>(
                name: "key_api",
                schema: "public",
                table: "e_invoices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            // Backfill. Until now key_api was the ticket id, recomputed on every call — which is the
            // bug this column fixes (ticket ids restart at 1 in every database, and all environments
            // share one MInvoice tenant, so ids collide and MInvoice returns someone else's invoice).
            //
            // PENDING rows have never reached the VAN (PublishAsync flips the row to PUBLISHING before
            // it calls), so they are safe to move onto a fresh GUID.
            //
            // Every other status may already have an invoice on the MInvoice side keyed by the ticket
            // id — including FAILED, whose failure may have been a transport exception thrown after
            // MInvoice accepted the submission. Those keep the old key so a later retry or reconcile
            // still dedups against the invoice that exists rather than issuing a second one.
            migrationBuilder.Sql("""
                UPDATE public.e_invoices
                SET    key_api = CASE
                           WHEN status = 'PENDING' THEN replace(gen_random_uuid()::text, '-', '')
                           ELSE ticket_id::text
                       END
                WHERE  key_api IS NULL;
                """);

            migrationBuilder.AlterColumn<string>(
                name: "key_api",
                schema: "public",
                table: "e_invoices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false);

            migrationBuilder.CreateIndex(
                name: "ix_e_invoices_key_api",
                schema: "public",
                table: "e_invoices",
                column: "key_api",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_e_invoices_key_api",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "key_api",
                schema: "public",
                table: "e_invoices");
        }
    }
}
