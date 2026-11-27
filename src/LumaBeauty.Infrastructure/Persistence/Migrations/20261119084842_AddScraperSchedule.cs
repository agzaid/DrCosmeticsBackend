using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddScraperSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ScraperSchedules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    TimeOfDayMinutes = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    LastRunStartedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastRunFinishedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastRunTotal = table.Column<int>(type: "int", nullable: false),
                    LastRunDone = table.Column<int>(type: "int", nullable: false),
                    LastRunFound = table.Column<int>(type: "int", nullable: false),
                    LastRunInterrupted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScraperSchedules", x => x.Id);
                    table.CheckConstraint("CK_ScraperSchedules_Run", "[LastRunFound] >= 0 AND [LastRunFound] <= [LastRunDone] AND [LastRunDone] <= [LastRunTotal]");
                    table.CheckConstraint("CK_ScraperSchedules_Singleton", "[Id] = 1");
                    table.CheckConstraint("CK_ScraperSchedules_TimeOfDay", "[TimeOfDayMinutes] BETWEEN 0 AND 1439");
                });

            // The one row the table may hold, switched off; saving the schedule only ever updates it.
            migrationBuilder.InsertData(
                table: "ScraperSchedules",
                columns: new[]
                {
                    "Id", "Enabled", "TimeOfDayMinutes", "UpdatedAtUtc", "UpdatedBy",
                    "LastRunTotal", "LastRunDone", "LastRunFound", "LastRunInterrupted"
                },
                values: new object[] { 1, false, 180, new DateTime(2026, 11, 19, 0, 0, 0, DateTimeKind.Utc), null, 0, 0, 0, false });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ScraperSchedules");
        }
    }
}
