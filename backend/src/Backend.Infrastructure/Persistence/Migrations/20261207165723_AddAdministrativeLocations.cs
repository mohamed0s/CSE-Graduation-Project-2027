using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAdministrativeLocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "administrative_locations",
                columns: table => new
                {
                    id = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    name_en = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    name_local = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    slug = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    latitude = table.Column<double>(type: "double precision", nullable: false),
                    longitude = table.Column<double>(type: "double precision", nullable: false),
                    level = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false),
                    parent_id = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    source_name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false, defaultValue: "OCHA COD-AB (HDX)"),
                    source_version = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, defaultValue: "1.0.0"),
                    is_manually_managed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_administrative_locations", x => x.id);
                    table.CheckConstraint("ck_administrative_locations_latitude", "latitude >= -90 AND latitude <= 90");
                    table.CheckConstraint("ck_administrative_locations_level", "level IN ('GOVERNORATE','DISTRICT','SHIYAKHA')");
                    table.CheckConstraint("ck_administrative_locations_longitude", "longitude >= -180 AND longitude <= 180");
                    table.CheckConstraint("ck_administrative_locations_parent_by_level", "(level = 'GOVERNORATE' AND parent_id IS NULL) OR (level <> 'GOVERNORATE' AND parent_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_administrative_locations_administrative_locations_parent_id",
                        column: x => x.parent_id,
                        principalTable: "administrative_locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_administrative_locations_level_is_active",
                table: "administrative_locations",
                columns: new[] { "level", "is_active" });

            migrationBuilder.CreateIndex(
                name: "ix_administrative_locations_name_en",
                table: "administrative_locations",
                column: "name_en");

            migrationBuilder.CreateIndex(
                name: "ix_administrative_locations_name_local",
                table: "administrative_locations",
                column: "name_local");

            migrationBuilder.CreateIndex(
                name: "ix_administrative_locations_parent_id",
                table: "administrative_locations",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_administrative_locations_parent_id_level_is_active",
                table: "administrative_locations",
                columns: new[] { "parent_id", "level", "is_active" });

            migrationBuilder.CreateIndex(
                name: "uq_administrative_locations_slug",
                table: "administrative_locations",
                column: "slug",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "administrative_locations");
        }
    }
}
