using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PoolSpel.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddIsPlayedToSystems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsPlayed",
                table: "systems",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsPlayed",
                table: "systems");
        }
    }
}
