using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TireScheduler.Api.Modules.Scheduling.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduleVersionNameIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "NameUpperCase",
                schema: "scheduling",
                table: "ScheduleVersions",
                type: "text",
                nullable: true,
                computedColumnSql: "upper(\"Name\")",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "UX_ScheduleVersions_Name",
                schema: "scheduling",
                table: "ScheduleVersions",
                column: "NameUpperCase",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_ScheduleVersions_Name",
                schema: "scheduling",
                table: "ScheduleVersions");

            migrationBuilder.DropColumn(
                name: "NameUpperCase",
                schema: "scheduling",
                table: "ScheduleVersions");
        }
    }
}
