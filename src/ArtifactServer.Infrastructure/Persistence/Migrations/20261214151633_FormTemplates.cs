using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ArtifactServer.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FormTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "parameters",
                table: "forms",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{}'::jsonb");

            migrationBuilder.AddColumn<Guid>(
                name: "template_id",
                table: "forms",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "template_version",
                table: "forms",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "form_templates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    slug = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    latest_version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_form_templates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "form_template_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    html = table.Column<string>(type: "text", nullable: false),
                    parameters = table.Column<string>(type: "jsonb", nullable: false),
                    fields = table.Column<string>(type: "jsonb", nullable: false),
                    change_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_form_template_versions", x => x.id);
                    table.ForeignKey(
                        name: "FK_form_template_versions_form_templates_template_id",
                        column: x => x.template_id,
                        principalTable: "form_templates",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_forms_template_id",
                table: "forms",
                column: "template_id");

            migrationBuilder.CreateIndex(
                name: "IX_form_template_versions_template_id_number",
                table: "form_template_versions",
                columns: new[] { "template_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_form_templates_slug",
                table: "form_templates",
                column: "slug",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_forms_form_templates_template_id",
                table: "forms",
                column: "template_id",
                principalTable: "form_templates",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_forms_form_templates_template_id",
                table: "forms");

            migrationBuilder.DropTable(
                name: "form_template_versions");

            migrationBuilder.DropTable(
                name: "form_templates");

            migrationBuilder.DropIndex(
                name: "IX_forms_template_id",
                table: "forms");

            migrationBuilder.DropColumn(
                name: "parameters",
                table: "forms");

            migrationBuilder.DropColumn(
                name: "template_id",
                table: "forms");

            migrationBuilder.DropColumn(
                name: "template_version",
                table: "forms");
        }
    }
}
