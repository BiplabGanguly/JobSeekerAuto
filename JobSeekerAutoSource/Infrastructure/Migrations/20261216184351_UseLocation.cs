using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobSeekerAutoSource.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class UseLocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "UseLocation",
                table: "Preferences",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UseLocation",
                table: "Preferences");
        }
    }
}
