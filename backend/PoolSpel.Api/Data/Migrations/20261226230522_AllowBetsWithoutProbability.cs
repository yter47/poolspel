using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PoolSpel.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AllowBetsWithoutProbability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<double>(
                name: "Probability",
                table: "oddset_bet_legs",
                type: "double precision",
                nullable: true,
                oldClrType: typeof(double),
                oldType: "double precision");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<double>(
                name: "Probability",
                table: "oddset_bet_legs",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0,
                oldClrType: typeof(double),
                oldType: "double precision",
                oldNullable: true);
        }
    }
}
