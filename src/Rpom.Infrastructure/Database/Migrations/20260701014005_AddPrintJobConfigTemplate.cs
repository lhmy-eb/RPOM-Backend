using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddPrintJobConfigTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "print_configs",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    counter_id = table.Column<int>(type: "integer", nullable: true),
                    kitchen_station_id = table.Column<int>(type: "integer", nullable: true),
                    print_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    printer_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_print_configs", x => x.id);
                    table.CheckConstraint("ck_print_config_scope", "(counter_id IS NOT NULL) <> (kitchen_station_id IS NOT NULL)");
                    table.CheckConstraint("ck_print_config_type", "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP')");
                    table.ForeignKey(
                        name: "fk_print_configs_counters_counter_id",
                        column: x => x.counter_id,
                        principalSchema: "public",
                        principalTable: "counters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_print_configs_kitchen_stations_kitchen_station_id",
                        column: x => x.kitchen_station_id,
                        principalSchema: "public",
                        principalTable: "kitchen_stations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "print_jobs",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    print_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    entity_id = table.Column<long>(type: "bigint", nullable: false),
                    printer_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    counter_id = table.Column<int>(type: "integer", nullable: true),
                    kitchen_station_id = table.Column<int>(type: "integer", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "PENDING"),
                    error_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    printed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_print_jobs", x => x.id);
                    table.CheckConstraint("ck_print_job_scope", "(counter_id IS NOT NULL) <> (kitchen_station_id IS NOT NULL)");
                    table.CheckConstraint("ck_print_job_status", "status IN ('PENDING', 'PRINTED', 'FAILED')");
                    table.CheckConstraint("ck_print_job_type", "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP')");
                    table.ForeignKey(
                        name: "fk_print_jobs_counters_counter_id",
                        column: x => x.counter_id,
                        principalSchema: "public",
                        principalTable: "counters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_print_jobs_kitchen_stations_kitchen_station_id",
                        column: x => x.kitchen_station_id,
                        principalSchema: "public",
                        principalTable: "kitchen_stations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "print_templates",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    print_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    file_content = table.Column<byte[]>(type: "bytea", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_print_templates", x => x.id);
                    table.CheckConstraint("ck_print_template_type", "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP')");
                });

            migrationBuilder.CreateIndex(
                name: "ux_print_config_counter_type",
                schema: "public",
                table: "print_configs",
                columns: new[] { "counter_id", "print_type" },
                unique: true,
                filter: "counter_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_print_config_kitchen_type",
                schema: "public",
                table: "print_configs",
                columns: new[] { "kitchen_station_id", "print_type" },
                unique: true,
                filter: "kitchen_station_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_print_job_poll_counter",
                schema: "public",
                table: "print_jobs",
                columns: new[] { "status", "counter_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_print_job_poll_kitchen",
                schema: "public",
                table: "print_jobs",
                columns: new[] { "status", "kitchen_station_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_print_jobs_counter_id",
                schema: "public",
                table: "print_jobs",
                column: "counter_id");

            migrationBuilder.CreateIndex(
                name: "ix_print_jobs_kitchen_station_id",
                schema: "public",
                table: "print_jobs",
                column: "kitchen_station_id");

            migrationBuilder.CreateIndex(
                name: "ix_print_templates_print_type",
                schema: "public",
                table: "print_templates",
                column: "print_type",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "print_configs",
                schema: "public");

            migrationBuilder.DropTable(
                name: "print_jobs",
                schema: "public");

            migrationBuilder.DropTable(
                name: "print_templates",
                schema: "public");
        }
    }
}
