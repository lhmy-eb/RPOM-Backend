using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rpom.Infrastructure.Database.Migrations
{
    /// <summary>
    ///     Data-only: drops the config row left behind by removing GetDeviceStatus, its sole
    ///     consumer. ConfigValueSeeder only ever inserts missing codes and never deletes, and
    ///     GetConfigValues reads the table directly rather than the ConfigCodes catalog, so
    ///     without this the orphan keeps showing up as an editable setting nothing reads.
    /// </summary>
    public partial class RemoveDeviceOnlineThresholdConfig : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DELETE FROM public.config_values WHERE code = 'device.online_threshold_seconds';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                INSERT INTO public.config_values (code, value, description, updated_at, value_type, "group")
                VALUES (
                    'device.online_threshold_seconds',
                    '120',
                    'Ngưỡng (giây) coi thiết bị (terminal/display) là ONLINE tính từ LastSeenAt.',
                    now(),
                    'NUMBER',
                    'CustomerDisplay')
                ON CONFLICT (code) DO NOTHING;
                """);
        }
    }
}
