using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RashePharma.Infrastructure.Data;

#nullable disable

namespace RashePharma.Infrastructure.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261210130000_AddB2BEnquiryApprovalOrders")]
public partial class AddB2BEnquiryApprovalOrders : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ShippingAddressLine1",
            table: "Enquiries",
            type: "nvarchar(max)",
            nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "ShippingAddressLine2",
            table: "Enquiries",
            type: "nvarchar(max)",
            nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "ShippingCity",
            table: "Enquiries",
            type: "nvarchar(max)",
            nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "ShippingState",
            table: "Enquiries",
            type: "nvarchar(max)",
            nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "ShippingPostalCode",
            table: "Enquiries",
            type: "nvarchar(max)",
            nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "ShippingCountry",
            table: "Enquiries",
            type: "nvarchar(max)",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "EnquiryId",
            table: "Orders",
            type: "int",
            nullable: true);
        migrationBuilder.AddColumn<DateTime>(
            name: "ApprovedAtUtc",
            table: "Orders",
            type: "datetime2",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_EnquiryId",
            table: "Orders",
            column: "EnquiryId",
            unique: true,
            filter: "[EnquiryId] IS NOT NULL");

        migrationBuilder.AddForeignKey(
            name: "FK_Orders_Enquiries_EnquiryId",
            table: "Orders",
            column: "EnquiryId",
            principalTable: "Enquiries",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Orders_Enquiries_EnquiryId",
            table: "Orders");
        migrationBuilder.DropIndex(
            name: "IX_Orders_EnquiryId",
            table: "Orders");
        migrationBuilder.DropColumn(name: "EnquiryId", table: "Orders");
        migrationBuilder.DropColumn(name: "ApprovedAtUtc", table: "Orders");
        migrationBuilder.DropColumn(name: "ShippingAddressLine1", table: "Enquiries");
        migrationBuilder.DropColumn(name: "ShippingAddressLine2", table: "Enquiries");
        migrationBuilder.DropColumn(name: "ShippingCity", table: "Enquiries");
        migrationBuilder.DropColumn(name: "ShippingState", table: "Enquiries");
        migrationBuilder.DropColumn(name: "ShippingPostalCode", table: "Enquiries");
        migrationBuilder.DropColumn(name: "ShippingCountry", table: "Enquiries");
    }
}
