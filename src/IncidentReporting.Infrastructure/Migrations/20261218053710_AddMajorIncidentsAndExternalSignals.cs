using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IncidentReporting.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMajorIncidentsAndExternalSignals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ExcludedFromStorms",
                table: "Incidents",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsMajor",
                table: "Incidents",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "ParentIncidentId",
                table: "Incidents",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ExternalSignals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ExternalKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Severity = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Url = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Components = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Relevant = table.Column<bool>(type: "bit", nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ResolvedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    FirstSeenAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastSeenAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalSignals", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Incidents_ParentIncidentId",
                table: "Incidents",
                column: "ParentIncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalSignals_Kind_ResolvedAtUtc",
                table: "ExternalSignals",
                columns: new[] { "Kind", "ResolvedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ExternalSignals_Source_Kind_ExternalKey",
                table: "ExternalSignals",
                columns: new[] { "Source", "Kind", "ExternalKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExternalSignals");

            migrationBuilder.DropIndex(
                name: "IX_Incidents_ParentIncidentId",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ExcludedFromStorms",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "IsMajor",
                table: "Incidents");

            migrationBuilder.DropColumn(
                name: "ParentIncidentId",
                table: "Incidents");
        }
    }
}
