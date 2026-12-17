using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WellSiteAutoPilot.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowGuidedModuleSubmissionWithdrawal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_guided_module_submissions_review_decision",
                schema: "logic",
                table: "guided_module_submissions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_guided_module_submissions_review_decision",
                schema: "logic",
                table: "guided_module_submissions",
                sql: "\"ReviewDecision\" IN ('Pending', 'ChangesRequested', 'Withdrawn')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_guided_module_submissions_review_decision",
                schema: "logic",
                table: "guided_module_submissions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_guided_module_submissions_review_decision",
                schema: "logic",
                table: "guided_module_submissions",
                sql: "\"ReviewDecision\" IN ('Pending', 'ChangesRequested')");
        }
    }
}
