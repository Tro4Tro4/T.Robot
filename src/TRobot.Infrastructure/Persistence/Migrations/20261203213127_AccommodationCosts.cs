using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TRobot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccommodationCosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AccommodationPricingSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    EventId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    ChildPercent = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 50)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccommodationPricingSettings", x => x.Id);
                    table.CheckConstraint("CK_AccommodationPricingSettings_ChildPercent", "ChildPercent BETWEEN 0 AND 100");
                    table.ForeignKey(
                        name: "FK_AccommodationPricingSettings_Events_EventId",
                        column: x => x.EventId,
                        principalTable: "Events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AccommodationRates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    EventId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Nights = table.Column<int>(type: "INTEGER", nullable: false),
                    Amount = table.Column<decimal>(type: "TEXT", precision: 12, scale: 2, nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccommodationRates", x => x.Id);
                    table.CheckConstraint("CK_AccommodationRates_Nights", "Nights BETWEEN 1 AND 30");
                    table.ForeignKey(
                        name: "FK_AccommodationRates_Events_EventId",
                        column: x => x.EventId,
                        principalTable: "Events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccommodationPricingSettings_EventId",
                table: "AccommodationPricingSettings",
                column: "EventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccommodationRates_EventId",
                table: "AccommodationRates",
                column: "EventId");

            migrationBuilder.CreateIndex(
                name: "IX_AccommodationRates_EventId_Nights",
                table: "AccommodationRates",
                columns: new[] { "EventId", "Nights" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccommodationPricingSettings");

            migrationBuilder.DropTable(
                name: "AccommodationRates");
        }
    }
}
