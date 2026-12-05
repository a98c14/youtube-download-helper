using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YoutubeDownloadHelper.Core.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Transcripts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "transcript",
                table: "watchers",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "transcript",
                table: "items",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "transcript_attempt",
                table: "items",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "transcript_error_args_json",
                table: "items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "transcript_error_category",
                table: "items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "transcript_error_code",
                table: "items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "transcript_error_message",
                table: "items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "transcript_next_attempt_at",
                table: "items",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "transcript_path",
                table: "items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "transcript_queued_at",
                table: "items",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "transcript_state",
                table: "items",
                type: "TEXT",
                nullable: false,
                defaultValue: "None"); // the enum's None; existing rows have no transcript

            migrationBuilder.AddColumn<string>(
                name: "transcript_wait",
                table: "items",
                type: "TEXT",
                nullable: false,
                defaultValue: "None"); // the enum's None; existing rows have no transcript

            migrationBuilder.CreateIndex(
                name: "ix_items_transcript_state",
                table: "items",
                column: "transcript_state");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_items_transcript_state",
                table: "items");

            migrationBuilder.DropColumn(
                name: "transcript",
                table: "watchers");

            migrationBuilder.DropColumn(
                name: "transcript",
                table: "items");

            migrationBuilder.DropColumn(
                name: "transcript_attempt",
                table: "items");

            migrationBuilder.DropColumn(
                name: "transcript_error_args_json",
                table: "items");

            migrationBuilder.DropColumn(
                name: "transcript_error_category",
                table: "items");

            migrationBuilder.DropColumn(
                name: "transcript_error_code",
                table: "items");

            migrationBuilder.DropColumn(
                name: "transcript_error_message",
                table: "items");

            migrationBuilder.DropColumn(
                name: "transcript_next_attempt_at",
                table: "items");

            migrationBuilder.DropColumn(
                name: "transcript_path",
                table: "items");

            migrationBuilder.DropColumn(
                name: "transcript_queued_at",
                table: "items");

            migrationBuilder.DropColumn(
                name: "transcript_state",
                table: "items");

            migrationBuilder.DropColumn(
                name: "transcript_wait",
                table: "items");
        }
    }
}
