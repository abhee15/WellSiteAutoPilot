#pragma warning disable CA1861
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WellSiteAutoPilot.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AssetScopedScheduledOccurrenceUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_executions_ConfigurationRevisionId_ScheduledForUtc",
                schema: "operations",
                table: "executions");

            migrationBuilder.CreateIndex(
                name: "IX_executions_ConfigurationRevisionId_ScheduledForUtc_AssetId",
                schema: "operations",
                table: "executions",
                columns: new[] { "ConfigurationRevisionId", "ScheduledForUtc", "AssetId" },
                unique: true,
                filter: "\"ScheduledForUtc\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_executions_ConfigurationRevisionId_ScheduledForUtc_AssetId",
                schema: "operations",
                table: "executions");

            migrationBuilder.CreateIndex(
                name: "IX_executions_ConfigurationRevisionId_ScheduledForUtc",
                schema: "operations",
                table: "executions",
                columns: new[] { "ConfigurationRevisionId", "ScheduledForUtc" },
                unique: true,
                filter: "\"ScheduledForUtc\" IS NOT NULL");
        }
    }
}
