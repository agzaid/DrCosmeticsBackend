using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RenameStoredFilesToFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_StoredFiles",
                schema: "document",
                table: "StoredFiles");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StoredFiles_Kind",
                schema: "document",
                table: "StoredFiles");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StoredFiles_SizeBytes",
                schema: "document",
                table: "StoredFiles");

            migrationBuilder.RenameTable(
                name: "StoredFiles",
                schema: "document",
                newName: "Files",
                newSchema: "document");

            migrationBuilder.AddPrimaryKey(
                name: "PK_Files",
                schema: "document",
                table: "Files",
                column: "Id");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Files_Kind",
                schema: "document",
                table: "Files",
                sql: "[Kind] IN ('Image', 'Document')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Files_SizeBytes",
                schema: "document",
                table: "Files",
                sql: "[SizeBytes] > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_Files",
                schema: "document",
                table: "Files");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Files_Kind",
                schema: "document",
                table: "Files");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Files_SizeBytes",
                schema: "document",
                table: "Files");

            migrationBuilder.RenameTable(
                name: "Files",
                schema: "document",
                newName: "StoredFiles",
                newSchema: "document");

            migrationBuilder.AddPrimaryKey(
                name: "PK_StoredFiles",
                schema: "document",
                table: "StoredFiles",
                column: "Id");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StoredFiles_Kind",
                schema: "document",
                table: "StoredFiles",
                sql: "[Kind] IN ('Image', 'Document')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StoredFiles_SizeBytes",
                schema: "document",
                table: "StoredFiles",
                sql: "[SizeBytes] > 0");
        }
    }
}
