using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RashePharma.Infrastructure.Data;

#nullable disable

namespace RashePharma.Infrastructure.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261229140000_AddDirectOrderIdempotency")]
public partial class AddDirectOrderIdempotency : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "IdempotencyKey",
            table: "Orders",
            type: "nvarchar(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "IdempotencyRequestHash",
            table: "Orders",
            type: "nvarchar(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_UserId_IdempotencyKey",
            table: "Orders",
            columns: new[] { "UserId", "IdempotencyKey" },
            unique: true,
            filter: "[IdempotencyKey] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Orders_UserId_IdempotencyKey",
            table: "Orders");
        migrationBuilder.DropColumn(name: "IdempotencyKey", table: "Orders");
        migrationBuilder.DropColumn(name: "IdempotencyRequestHash", table: "Orders");
    }
}
