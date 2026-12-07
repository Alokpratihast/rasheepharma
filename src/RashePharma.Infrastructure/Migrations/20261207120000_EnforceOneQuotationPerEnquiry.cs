using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RashePharma.Infrastructure.Migrations
{
    public partial class EnforceOneQuotationPerEnquiry : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (
                    SELECT EnquiryId
                    FROM Quotations
                    GROUP BY EnquiryId
                    HAVING COUNT(*) > 1
                )
                    THROW 51000, 'Cannot enforce one quotation per enquiry: duplicate quotations exist. Resolve them manually before retrying this migration.', 1;
                """);

            // InitialCreate already creates a non-unique index with this name.
            // Replace it with the unique index required by the one-quotation-per-enquiry rule.
            migrationBuilder.DropIndex(
                name: "IX_Quotations_EnquiryId",
                table: "Quotations");

            migrationBuilder.CreateIndex(
                name: "IX_Quotations_EnquiryId",
                table: "Quotations",
                column: "EnquiryId",
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_Quotations_EnquiryId", table: "Quotations");
            migrationBuilder.CreateIndex(
                name: "IX_Quotations_EnquiryId",
                table: "Quotations",
                column: "EnquiryId");
        }
    }
}
