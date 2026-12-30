using Microsoft.EntityFrameworkCore.Migrations;

public partial class ExpandStatusColumn : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Keep State and LegacyStatus until all readers have switched to the new columns.
        migrationBuilder.AddColumn<string>(
            name: "Status", table: "Accounts", maxLength: 32, nullable: true);
        migrationBuilder.AddColumn<int>(
            name: "StatusCode", table: "Accounts", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // efvet-ignore EF001: roll back writers before dropping the new column
        migrationBuilder.DropColumn("StatusCode", "Accounts");
        // efvet-ignore EF001: State remains available to the previous release
        migrationBuilder.DropColumn("Status", "Accounts");
    }
}
