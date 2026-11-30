using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NO23.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class LinkPersonalTrainingRequestToLesson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PersonalTrainingSessionId",
                table: "PersonalTrainingRequests",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PersonalTrainingRequests_PersonalTrainingSessionId",
                table: "PersonalTrainingRequests",
                column: "PersonalTrainingSessionId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_PersonalTrainingRequests_PersonalTrainingSessions_PersonalT~",
                table: "PersonalTrainingRequests",
                column: "PersonalTrainingSessionId",
                principalTable: "PersonalTrainingSessions",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // Community event times typed in the admin form (club time, Istanbul) used to be saved as
            // if they were UTC. Istanbul is UTC+3 all year, so move them back three hours. The two
            // built-in sample events were created with real UTC times and stay as they are.
            migrationBuilder.Sql("""
                UPDATE "CommunityEvents"
                SET "StartsAtUtc" = "StartsAtUtc" - INTERVAL '3 hours',
                    "EndsAtUtc" = "EndsAtUtc" - INTERVAL '3 hours'
                WHERE "Slug" NOT IN ('no23-run-club-morning-session', 'performance-nutrition-workshop');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "CommunityEvents"
                SET "StartsAtUtc" = "StartsAtUtc" + INTERVAL '3 hours',
                    "EndsAtUtc" = "EndsAtUtc" + INTERVAL '3 hours'
                WHERE "Slug" NOT IN ('no23-run-club-morning-session', 'performance-nutrition-workshop');
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_PersonalTrainingRequests_PersonalTrainingSessions_PersonalT~",
                table: "PersonalTrainingRequests");

            migrationBuilder.DropIndex(
                name: "IX_PersonalTrainingRequests_PersonalTrainingSessionId",
                table: "PersonalTrainingRequests");

            migrationBuilder.DropColumn(
                name: "PersonalTrainingSessionId",
                table: "PersonalTrainingRequests");
        }
    }
}
