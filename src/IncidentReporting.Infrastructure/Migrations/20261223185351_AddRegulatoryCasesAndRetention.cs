using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IncidentReporting.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRegulatoryCasesAndRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AnonymizedAtUtc",
                table: "Incidents",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RegulatoryCases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AwareAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    DeclaredByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EarlyWarningSentAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    EarlyWarningReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    NotificationSentAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    NotificationReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    FinalReportSentAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    FinalReportReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    WithdrawnAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    WithdrawnReason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    RemindersSent = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RegulatoryCases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RegulatoryCases_Incidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "Incidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RegulatoryCases_IncidentId",
                table: "RegulatoryCases",
                column: "IncidentId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RegulatoryCases");

            migrationBuilder.DropColumn(
                name: "AnonymizedAtUtc",
                table: "Incidents");
        }
    }
}
