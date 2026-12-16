using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AntennaReader.Migrations
{
    /// <summary>
    /// the tuning values of the removed shortest-path and Fourier methods leave the settings table
    /// </summary>
    public partial class RemoveOldTracingTuning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ImageSaturationThreshold",
                table: "DrawingCanvasSettings");

            migrationBuilder.DropColumn(
                name: "ImageDarkThreshold",
                table: "DrawingCanvasSettings");

            migrationBuilder.DropColumn(
                name: "CenterDeadzonePercent",
                table: "DrawingCanvasSettings");

            migrationBuilder.DropColumn(
                name: "PreBlurKernelSize",
                table: "DrawingCanvasSettings");

            migrationBuilder.DropColumn(
                name: "DpEpsilon",
                table: "DrawingCanvasSettings");

            migrationBuilder.DropColumn(
                name: "DpSyncInterval",
                table: "DrawingCanvasSettings");

            migrationBuilder.DropColumn(
                name: "DpMaxShift",
                table: "DrawingCanvasSettings");

            migrationBuilder.DropColumn(
                name: "FourierHarmonics",
                table: "DrawingCanvasSettings");

            migrationBuilder.DropColumn(
                name: "FaVariance",
                table: "DrawingCanvasSettings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ImageSaturationThreshold",
                table: "DrawingCanvasSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 40);

            migrationBuilder.AddColumn<int>(
                name: "ImageDarkThreshold",
                table: "DrawingCanvasSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 100);

            migrationBuilder.AddColumn<double>(
                name: "CenterDeadzonePercent",
                table: "DrawingCanvasSettings",
                type: "REAL",
                nullable: false,
                defaultValue: 0.1);

            migrationBuilder.AddColumn<int>(
                name: "PreBlurKernelSize",
                table: "DrawingCanvasSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 5);

            migrationBuilder.AddColumn<double>(
                name: "DpEpsilon",
                table: "DrawingCanvasSettings",
                type: "REAL",
                nullable: false,
                defaultValue: 1.8);

            migrationBuilder.AddColumn<int>(
                name: "DpSyncInterval",
                table: "DrawingCanvasSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "DpMaxShift",
                table: "DrawingCanvasSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 4);

            migrationBuilder.AddColumn<int>(
                name: "FourierHarmonics",
                table: "DrawingCanvasSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 10);

            migrationBuilder.AddColumn<double>(
                name: "FaVariance",
                table: "DrawingCanvasSettings",
                type: "REAL",
                nullable: false,
                defaultValue: 20.0);
        }
    }
}
