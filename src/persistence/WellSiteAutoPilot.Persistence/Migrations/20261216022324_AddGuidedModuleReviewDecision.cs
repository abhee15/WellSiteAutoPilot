using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WellSiteAutoPilot.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGuidedModuleReviewDecision : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DecisionAtUtc",
                schema: "logic",
                table: "guided_module_submissions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DecisionByIdentity",
                schema: "logic",
                table: "guided_module_submissions",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DecisionByUserId",
                schema: "logic",
                table: "guided_module_submissions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DecisionReason",
                schema: "logic",
                table: "guided_module_submissions",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewDecision",
                schema: "logic",
                table: "guided_module_submissions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Pending");

            migrationBuilder.AddCheckConstraint(
                name: "CK_guided_module_submissions_review_decision",
                schema: "logic",
                table: "guided_module_submissions",
                sql: "\"ReviewDecision\" IN ('Pending', 'ChangesRequested')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_guided_module_submissions_review_decision",
                schema: "logic",
                table: "guided_module_submissions");

            migrationBuilder.DropColumn(
                name: "DecisionAtUtc",
                schema: "logic",
                table: "guided_module_submissions");

            migrationBuilder.DropColumn(
                name: "DecisionByIdentity",
                schema: "logic",
                table: "guided_module_submissions");

            migrationBuilder.DropColumn(
                name: "DecisionByUserId",
                schema: "logic",
                table: "guided_module_submissions");

            migrationBuilder.DropColumn(
                name: "DecisionReason",
                schema: "logic",
                table: "guided_module_submissions");

            migrationBuilder.DropColumn(
                name: "ReviewDecision",
                schema: "logic",
                table: "guided_module_submissions");
        }
    }
}
