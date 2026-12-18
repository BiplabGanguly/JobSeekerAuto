using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobSeekerAutoSource.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class LimitDailyMailToTen : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE [Preferences] SET [DailyLimit] = 10 WHERE [DailyLimit] > 10");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Preferences_DailyLimit",
                table: "Preferences");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Preferences_DailyLimit",
                table: "Preferences",
                sql: "[DailyLimit] BETWEEN 1 AND 10");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Preferences_DailyLimit",
                table: "Preferences");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Preferences_DailyLimit",
                table: "Preferences",
                sql: "[DailyLimit] BETWEEN 1 AND 30");
        }
    }
}
