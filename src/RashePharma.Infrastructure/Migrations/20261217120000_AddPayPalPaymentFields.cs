using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RashePharma.Infrastructure.Data;

#nullable disable

namespace RashePharma.Infrastructure.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261217120000_AddPayPalPaymentFields")]
public partial class AddPayPalPaymentFields : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PayPalOrderId",
            table: "Payments",
            type: "nvarchar(450)",
            maxLength: 450,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PayPalCaptureId",
            table: "Payments",
            type: "nvarchar(450)",
            maxLength: 450,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Payments_PayPalOrderId",
            table: "Payments",
            column: "PayPalOrderId",
            unique: true,
            filter: "[PayPalOrderId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Payments_PayPalCaptureId",
            table: "Payments",
            column: "PayPalCaptureId",
            unique: true,
            filter: "[PayPalCaptureId] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Payments_PayPalOrderId",
            table: "Payments");

        migrationBuilder.DropIndex(
            name: "IX_Payments_PayPalCaptureId",
            table: "Payments");

        migrationBuilder.DropColumn(name: "PayPalOrderId", table: "Payments");
        migrationBuilder.DropColumn(name: "PayPalCaptureId", table: "Payments");
    }
}
