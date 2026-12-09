using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace RashePharma.Infrastructure.Migrations;
public partial class AddCategoryImageManagement : Migration
{
 protected override void Up(MigrationBuilder m) => m.AddColumn<string>(name:"ImageStorageKey",table:"Categories",type:"nvarchar(2048)",maxLength:2048,nullable:true);
 protected override void Down(MigrationBuilder m) => m.DropColumn(name:"ImageStorageKey",table:"Categories");
}