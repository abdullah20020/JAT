using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace JobHunter.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSourcesNotificationsLogsAndStates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastSeenAt",
                table: "Jobs",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "SearchEnabled",
                table: "AspNetUsers",
                type: "bit",
                nullable: false,
                defaultValue: true);

            // Existing jobs were last seen when they were discovered.
            migrationBuilder.Sql("UPDATE [Jobs] SET [LastSeenAt] = [DiscoveredAt] WHERE [LastSeenAt] IS NULL");

            migrationBuilder.CreateTable(
                name: "JobSources",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Key = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    DisplayName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    LastRunAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastSuccessAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ConsecutiveFailures = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobSources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Notifications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Message = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    JobId = table.Column<int>(type: "int", nullable: true),
                    MatchResultId = table.Column<int>(type: "int", nullable: true),
                    IsRead = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Notifications_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Notifications_Jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SearchExecutionLogs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                    PreferenceId = table.Column<int>(type: "int", nullable: true),
                    SourceKey = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Query = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    StartedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DurationMs = table.Column<int>(type: "int", nullable: false),
                    ResultCount = table.Column<int>(type: "int", nullable: false),
                    NewJobCount = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Error = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SearchExecutionLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UserJobStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    JobId = table.Column<int>(type: "int", nullable: false),
                    IsSaved = table.Column<bool>(type: "bit", nullable: false),
                    IsDismissed = table.Column<bool>(type: "bit", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserJobStates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UserJobStates_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_UserJobStates_Jobs_JobId",
                        column: x => x.JobId,
                        principalTable: "Jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "JobSources",
                columns: new[] { "Id", "ConsecutiveFailures", "DisplayName", "IsEnabled", "Key", "Kind", "LastError", "LastRunAt", "LastSuccessAt" },
                values: new object[,]
                {
                    { 1, 0, "Greenhouse job boards", true, "Greenhouse", "Api", null, null, null },
                    { 2, 0, "Adzuna", true, "Adzuna", "Api", null, null, null },
                    { 3, 0, "Jooble", true, "Jooble", "Api", null, null, null },
                    { 4, 0, "Tavily web search", false, "Tavily", "Search", null, null, null },
                    { 5, 0, "LinkedIn (alert emails)", true, "LinkedIn", "AlertEmail", null, null, null },
                    { 6, 0, "Indeed (alert emails)", true, "Indeed", "AlertEmail", null, null, null },
                    { 7, 0, "Bayt (alert emails)", true, "Bayt", "AlertEmail", null, null, null },
                    { 8, 0, "Wuzzuf (alert emails)", true, "Wuzzuf", "AlertEmail", null, null, null },
                    { 9, 0, "Added by hand", true, "Manual", "Manual", null, null, null }
                });

            migrationBuilder.CreateIndex(
                name: "IX_JobSources_Key",
                table: "JobSources",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_JobId",
                table: "Notifications",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_UserId_IsRead_CreatedAt",
                table: "Notifications",
                columns: new[] { "UserId", "IsRead", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_UserId_Type_JobId",
                table: "Notifications",
                columns: new[] { "UserId", "Type", "JobId" },
                unique: true,
                filter: "[JobId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SearchExecutionLogs_PreferenceId_SourceKey_StartedAt",
                table: "SearchExecutionLogs",
                columns: new[] { "PreferenceId", "SourceKey", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SearchExecutionLogs_StartedAt",
                table: "SearchExecutionLogs",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_SearchExecutionLogs_UserId_StartedAt",
                table: "SearchExecutionLogs",
                columns: new[] { "UserId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_UserJobStates_JobId",
                table: "UserJobStates",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_UserJobStates_UserId_IsDismissed",
                table: "UserJobStates",
                columns: new[] { "UserId", "IsDismissed" });

            migrationBuilder.CreateIndex(
                name: "IX_UserJobStates_UserId_IsSaved",
                table: "UserJobStates",
                columns: new[] { "UserId", "IsSaved" });

            migrationBuilder.CreateIndex(
                name: "IX_UserJobStates_UserId_JobId",
                table: "UserJobStates",
                columns: new[] { "UserId", "JobId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JobSources");

            migrationBuilder.DropTable(
                name: "Notifications");

            migrationBuilder.DropTable(
                name: "SearchExecutionLogs");

            migrationBuilder.DropTable(
                name: "UserJobStates");

            migrationBuilder.DropColumn(
                name: "LastSeenAt",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "SearchEnabled",
                table: "AspNetUsers");
        }
    }
}
