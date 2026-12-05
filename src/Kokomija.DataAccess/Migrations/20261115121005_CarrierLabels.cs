using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kokomija.Data.Migrations
{
    /// <inheritdoc />
    public partial class CarrierLabels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CarrierShipmentId",
                table: "OrderShipments",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LabelAttempts",
                table: "OrderShipments",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "LabelFile",
                table: "OrderShipments",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LabelNote",
                table: "OrderShipments",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LabelRequestedAt",
                table: "OrderShipments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LabelState",
                table: "OrderShipments",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CarrierShipmentId",
                table: "OrderShipments");

            migrationBuilder.DropColumn(
                name: "LabelAttempts",
                table: "OrderShipments");

            migrationBuilder.DropColumn(
                name: "LabelFile",
                table: "OrderShipments");

            migrationBuilder.DropColumn(
                name: "LabelNote",
                table: "OrderShipments");

            migrationBuilder.DropColumn(
                name: "LabelRequestedAt",
                table: "OrderShipments");

            migrationBuilder.DropColumn(
                name: "LabelState",
                table: "OrderShipments");
        }
    }
}
