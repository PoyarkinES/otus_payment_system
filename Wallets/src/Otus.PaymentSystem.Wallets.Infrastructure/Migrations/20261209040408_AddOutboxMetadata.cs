using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Otus.PaymentSystem.Wallets.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboxMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CorrelationId",
                table: "Outbox",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<string>(
                name: "EventName",
                table: "Outbox",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Temporary defaults backfill existing rows; drop them so new records must provide metadata.
            migrationBuilder.AlterColumn<Guid>(
                name: "CorrelationId",
                table: "Outbox",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldDefaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AlterColumn<string>(
                name: "EventName",
                table: "Outbox",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text",
                oldDefaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_Outbox_OccurredAt_Pending",
                table: "Outbox",
                column: "OccurredAt",
                filter: "\"PublishedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Outbox_OccurredAt_Pending",
                table: "Outbox");

            migrationBuilder.DropColumn(
                name: "CorrelationId",
                table: "Outbox");

            migrationBuilder.DropColumn(
                name: "EventName",
                table: "Outbox");
        }
    }
}
