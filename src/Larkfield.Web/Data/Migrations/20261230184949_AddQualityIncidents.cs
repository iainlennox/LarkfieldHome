using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Larkfield.Web.Data.Migrations;

/// <inheritdoc />
public partial class _20261230184949_AddQualityIncidents : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "QualityIncidents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                ItemNo = table.Column<string>(type: "TEXT", nullable: false),
                Warehouse = table.Column<string>(type: "TEXT", nullable: false),
                Quantity = table.Column<int>(type: "INTEGER", nullable: false),
                Reason = table.Column<string>(type: "TEXT", nullable: false),
                Description = table.Column<string>(type: "TEXT", nullable: false),
                Photos = table.Column<string>(type: "TEXT", nullable: false),
                Status = table.Column<string>(type: "TEXT", nullable: false),
                ReportedBy = table.Column<string>(type: "TEXT", nullable: false),
                ReportedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                ReviewedBy = table.Column<string>(type: "TEXT", nullable: true),
                ReviewedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_QualityIncidents", x => x.Id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "QualityIncidents");
    }
}
