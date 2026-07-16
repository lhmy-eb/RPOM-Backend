using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddEInvoiceLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "buyer_type",
                schema: "public",
                table: "e_invoices",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "INDIVIDUAL");

            migrationBuilder.AddColumn<string>(
                name: "cccd",
                schema: "public",
                table: "e_invoices",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invoice_guid",
                schema: "public",
                table: "e_invoices",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "invoice_number",
                schema: "public",
                table: "e_invoices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invoice_series",
                schema: "public",
                table: "e_invoices",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_error",
                schema: "public",
                table: "e_invoices",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "lookup_code",
                schema: "public",
                table: "e_invoices",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "mcqt",
                schema: "public",
                table: "e_invoices",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "phone_number",
                schema: "public",
                table: "e_invoices",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "published_at",
                schema: "public",
                table: "e_invoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "retry_count",
                schema: "public",
                table: "e_invoices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "scheduled_publish_at",
                schema: "public",
                table: "e_invoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "public",
                table: "e_invoices",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "PENDING");

            migrationBuilder.AddColumn<int>(
                name: "version",
                schema: "public",
                table: "e_invoices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "ix_e_invoices_status_scheduled_publish_at",
                schema: "public",
                table: "e_invoices",
                columns: new[] { "status", "scheduled_publish_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_e_invoices_status_scheduled_publish_at",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "buyer_type",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "cccd",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "invoice_guid",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "invoice_number",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "invoice_series",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "last_error",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "lookup_code",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "mcqt",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "phone_number",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "published_at",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "retry_count",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "scheduled_publish_at",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "public",
                table: "e_invoices");

            migrationBuilder.DropColumn(
                name: "version",
                schema: "public",
                table: "e_invoices");
        }
    }
}
