using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class ReconcileEInvoiceSnapshot : Migration
    {
        // Snapshot-only migration. The e-invoice lifecycle columns are already created by
        // 20260712045446_AddEInvoiceLifecycle; this migration exists solely to reconcile the
        // ModelSnapshot after merging the e-invoice branch into cashier-pricing (the merge took
        // cashier-pricing's snapshot, which lacked the e-invoice columns). Up/Down are intentionally
        // empty so a fresh database does not try to add the same columns twice.

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
