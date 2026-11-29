using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatGit.Data.Migrations
{
    /// <inheritdoc />
    public partial class SeenUrl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SeenUrl",
                table: "SystemSetting",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SeenUrl",
                table: "SystemSetting");
        }
    }
}
