using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PoolSpel.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOddsetDiary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "oddset_bets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ClientKey = table.Column<string>(type: "text", nullable: false),
                    Bookmaker = table.Column<string>(type: "text", nullable: false),
                    PlacedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StakePerRow = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    Sizes = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_oddset_bets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "oddset_closing_fetches",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    LeaguePath = table.Column<string>(type: "text", nullable: false),
                    FetchedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Ok = table.Column<bool>(type: "boolean", nullable: false),
                    Credits = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_oddset_closing_fetches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "oddset_bet_legs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    BetId = table.Column<int>(type: "integer", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    EventId = table.Column<long>(type: "bigint", nullable: false),
                    SelectionId = table.Column<string>(type: "text", nullable: false),
                    HomeTeam = table.Column<string>(type: "text", nullable: false),
                    AwayTeam = table.Column<string>(type: "text", nullable: false),
                    League = table.Column<string>(type: "text", nullable: false),
                    LeaguePath = table.Column<string>(type: "text", nullable: false),
                    EnglishHome = table.Column<string>(type: "text", nullable: true),
                    EnglishAway = table.Column<string>(type: "text", nullable: true),
                    Start = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Market = table.Column<string>(type: "text", nullable: false),
                    Label = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Odds = table.Column<decimal>(type: "numeric(10,3)", precision: 10, scale: 3, nullable: false),
                    Probability = table.Column<double>(type: "double precision", nullable: false),
                    SharpKey = table.Column<string>(type: "text", nullable: true),
                    SharpFairOdds = table.Column<double>(type: "double precision", nullable: true),
                    SharpSource = table.Column<string>(type: "text", nullable: true),
                    SharpAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NewsVerdict = table.Column<string>(type: "text", nullable: true),
                    NewsReason = table.Column<string>(type: "text", nullable: true),
                    NewsSource = table.Column<string>(type: "text", nullable: true),
                    NewsCheckedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Result = table.Column<string>(type: "text", nullable: true),
                    ClosingFairOdds = table.Column<double>(type: "double precision", nullable: true),
                    ClosingSource = table.Column<string>(type: "text", nullable: true),
                    ClosingAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClosingNote = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_oddset_bet_legs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_oddset_bet_legs_oddset_bets_BetId",
                        column: x => x.BetId,
                        principalTable: "oddset_bets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_oddset_bet_legs_BetId",
                table: "oddset_bet_legs",
                column: "BetId");

            migrationBuilder.CreateIndex(
                name: "IX_oddset_bets_ClientKey",
                table: "oddset_bets",
                column: "ClientKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "oddset_bet_legs");

            migrationBuilder.DropTable(
                name: "oddset_closing_fetches");

            migrationBuilder.DropTable(
                name: "oddset_bets");
        }
    }
}
