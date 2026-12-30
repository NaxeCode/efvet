using Microsoft.EntityFrameworkCore.Migrations;

public partial class DropAndRename : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "LegacyStatus", table: "Accounts");
        migrationBuilder.RenameColumn(name: "State", table: "Accounts", newName: "Status");
        migrationBuilder.AddColumn<int>(name: "StatusCode", table: "Accounts", nullable: false);
        migrationBuilder.CreateIndex("IX_Accounts_StatusCode", "Accounts", "StatusCode");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
