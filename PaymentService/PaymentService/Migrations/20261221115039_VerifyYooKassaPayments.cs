using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentService.Migrations
{
    /// <inheritdoc />
    public partial class VerifyYooKassaPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_payment_sessions_products_product_id",
                table: "payment_sessions");

            migrationBuilder.AddColumn<bool>(
                name: "is_active",
                table: "products",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<decimal>(
                name: "amount",
                table: "payment_sessions",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "currency",
                table: "payment_sessions",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_test",
                table: "payment_sessions",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "next_check_at",
                table: "payment_sessions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "shop_id",
                table: "payment_sessions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "yoo_kassa_payment_id",
                table: "payment_sessions",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_payment_sessions_next_check_at",
                table: "payment_sessions",
                column: "next_check_at",
                filter: "next_check_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_payment_sessions_yoo_kassa_payment_id",
                table: "payment_sessions",
                column: "yoo_kassa_payment_id",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_payment_sessions_products_product_id",
                table: "payment_sessions",
                column: "product_id",
                principalTable: "products",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_payment_sessions_products_product_id",
                table: "payment_sessions");

            migrationBuilder.DropIndex(
                name: "ix_payment_sessions_next_check_at",
                table: "payment_sessions");

            migrationBuilder.DropIndex(
                name: "ix_payment_sessions_yoo_kassa_payment_id",
                table: "payment_sessions");

            migrationBuilder.DropColumn(
                name: "is_active",
                table: "products");

            migrationBuilder.DropColumn(
                name: "amount",
                table: "payment_sessions");

            migrationBuilder.DropColumn(
                name: "currency",
                table: "payment_sessions");

            migrationBuilder.DropColumn(
                name: "is_test",
                table: "payment_sessions");

            migrationBuilder.DropColumn(
                name: "next_check_at",
                table: "payment_sessions");

            migrationBuilder.DropColumn(
                name: "shop_id",
                table: "payment_sessions");

            migrationBuilder.DropColumn(
                name: "yoo_kassa_payment_id",
                table: "payment_sessions");

            migrationBuilder.AddForeignKey(
                name: "fk_payment_sessions_products_product_id",
                table: "payment_sessions",
                column: "product_id",
                principalTable: "products",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
