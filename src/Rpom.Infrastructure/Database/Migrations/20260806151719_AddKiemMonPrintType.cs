using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddKiemMonPrintType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_print_job_type",
                schema: "public",
                table: "print_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_print_config_type",
                schema: "public",
                table: "print_configs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_print_job_type",
                schema: "public",
                table: "print_jobs",
                sql: "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP', 'KIEM_MON')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_print_config_type",
                schema: "public",
                table: "print_configs",
                sql: "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP', 'KIEM_MON')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_print_job_type",
                schema: "public",
                table: "print_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_print_config_type",
                schema: "public",
                table: "print_configs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_print_job_type",
                schema: "public",
                table: "print_jobs",
                sql: "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_print_config_type",
                schema: "public",
                table: "print_configs",
                sql: "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP')");
        }
    }
}
