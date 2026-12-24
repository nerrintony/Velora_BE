using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Velora.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddUpdateDttmProducts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "UpdateAt",
                table: "Products",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UpdateAt",
                table: "Products");
        }
    }
}
