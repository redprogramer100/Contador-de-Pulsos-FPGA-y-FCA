using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ElectronicaLab.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QaHardeningIteration1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IntegrityMac",
                table: "Users",
                type: "TEXT",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "LoginThrottles",
                columns: table => new
                {
                    KeyHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    FailedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LockoutLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    LockoutEndUtc = table.Column<long>(type: "INTEGER", nullable: true),
                    LastFailureUtc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LoginThrottles", x => x.KeyHash);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LoginThrottles_LastFailureUtc",
                table: "LoginThrottles",
                column: "LastFailureUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LoginThrottles");

            migrationBuilder.DropColumn(
                name: "IntegrityMac",
                table: "Users");
        }
    }
}
