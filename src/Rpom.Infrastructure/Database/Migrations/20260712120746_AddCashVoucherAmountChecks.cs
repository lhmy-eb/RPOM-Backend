using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddCashVoucherAmountChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_receive_amount_positive",
                schema: "public",
                table: "receives",
                sql: "amount > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_payment_amount_positive",
                schema: "public",
                table: "payments",
                sql: "amount > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_receive_amount_positive",
                schema: "public",
                table: "receives");

            migrationBuilder.DropCheckConstraint(
                name: "ck_payment_amount_positive",
                schema: "public",
                table: "payments");
        }
    }
}
