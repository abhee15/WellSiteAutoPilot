using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WellSiteAutoPilot.Persistence.Migrations
{
    /// <summary>
    /// Guided authoring builds rules modules only; the threshold and pressure difference drafts it once saved can no
    /// longer be tried, submitted or reviewed. Those drafts (their saved content carries a threshold definition) and
    /// their submissions are removed, as for the provider-first change. Approved modules stay in the catalogue and keep
    /// running, because the package and its approval live there, not in the draft. The schema is unchanged.
    /// </summary>
    public partial class RemoveLegacyThresholdGuidedDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM logic.guided_module_submissions s
                USING logic.guided_module_drafts d
                WHERE s."DraftId" = d."Id" AND jsonb_typeof(d."ContentJson" -> 'definition') = 'object';
                DELETE FROM logic.guided_module_drafts
                WHERE jsonb_typeof("ContentJson" -> 'definition') = 'object';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
