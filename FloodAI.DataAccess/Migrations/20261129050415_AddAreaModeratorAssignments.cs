using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FloodAI.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class AddAreaModeratorAssignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "area_moderator_assignments",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    area_id = table.Column<long>(type: "bigint", nullable: false),
                    assigned_by_id = table.Column<long>(type: "bigint", nullable: false),
                    assigned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP"),
                    revoked_by_id = table.Column<long>(type: "bigint", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_area_moderator_assignments", x => x.id);
                    table.CheckConstraint("ck_area_moderator_assignments_revocation", "(revoked_at IS NULL AND revoked_by_id IS NULL) OR (revoked_at >= assigned_at AND revoked_at IS NOT NULL AND revoked_by_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_area_moderator_assignments_areas_area_id",
                        column: x => x.area_id,
                        principalTable: "areas",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_area_moderator_assignments_users_assigned_by_id",
                        column: x => x.assigned_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_area_moderator_assignments_users_revoked_by_id",
                        column: x => x.revoked_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_area_moderator_assignments_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_area_moderator_assignments_area_id",
                table: "area_moderator_assignments",
                column: "area_id");

            migrationBuilder.CreateIndex(
                name: "IX_area_moderator_assignments_assigned_by_id",
                table: "area_moderator_assignments",
                column: "assigned_by_id");

            migrationBuilder.CreateIndex(
                name: "IX_area_moderator_assignments_revoked_by_id",
                table: "area_moderator_assignments",
                column: "revoked_by_id");

            migrationBuilder.CreateIndex(
                name: "ux_area_moderator_assignments_active",
                table: "area_moderator_assignments",
                columns: new[] { "user_id", "area_id" },
                unique: true,
                filter: "revoked_at IS NULL");

            migrationBuilder.Sql("ALTER TABLE area_moderator_assignments ENABLE ROW LEVEL SECURITY;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "area_moderator_assignments");
        }
    }
}
