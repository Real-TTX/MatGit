using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MatGit.Data.Migrations
{
    /// <inheritdoc />
    public partial class CheckSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "SourceId",
                table: "CommitStatus",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CheckSource",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RepositoryId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Contexts = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    SecretHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SecretPrefix = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    LastUsedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckSource", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CheckSource_Repository_RepositoryId",
                        column: x => x.RepositoryId,
                        principalTable: "Repository",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CommitStatus_SourceId",
                table: "CommitStatus",
                column: "SourceId");

            migrationBuilder.CreateIndex(
                name: "IX_CheckSource_RepositoryId_Name",
                table: "CheckSource",
                columns: new[] { "RepositoryId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CheckSource_SecretHash",
                table: "CheckSource",
                column: "SecretHash",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_CommitStatus_CheckSource_SourceId",
                table: "CommitStatus",
                column: "SourceId",
                principalTable: "CheckSource",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CommitStatus_CheckSource_SourceId",
                table: "CommitStatus");

            migrationBuilder.DropTable(
                name: "CheckSource");

            migrationBuilder.DropIndex(
                name: "IX_CommitStatus_SourceId",
                table: "CommitStatus");

            migrationBuilder.DropColumn(
                name: "SourceId",
                table: "CommitStatus");
        }
    }
}
