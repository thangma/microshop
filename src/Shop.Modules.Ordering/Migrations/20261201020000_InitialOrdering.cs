using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shop.Modules.Ordering.Data;

namespace Shop.Modules.Ordering.Migrations;

/// <summary>
/// Creates <c>ordering.orders</c> and <c>ordering.order_lines</c>. Written by hand
/// (docs/QUESTIONS.md Q2) and applied by the integration tests to a real PostgreSQL container.
/// </summary>
[DbContext(typeof(OrderingDbContext))]
[Migration("20261201020000_InitialOrdering")]
public sealed class InitialOrdering : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.EnsureSchema(name: OrderingDbContext.Schema);

        migrationBuilder.CreateTable(
            name: "orders",
            schema: OrderingDbContext.Schema,
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                customer_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                cancel_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                subtotal = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                discount_amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                total = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                order_deadline = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                payment_deadline = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_orders", x => x.id);
                table.CheckConstraint("ck_orders_status", "status in ('Pending', 'Confirmed', 'Cancelled')");
            });

        migrationBuilder.CreateTable(
            name: "order_lines",
            schema: OrderingDbContext.Schema,
            columns: table => new
            {
                order_id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<int>(type: "integer", nullable: false),
                unit_price = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_order_lines", x => new { x.order_id, x.product_id });
                table.ForeignKey(
                    name: "fk_order_lines_orders_order_id",
                    column: x => x.order_id,
                    principalSchema: OrderingDbContext.Schema,
                    principalTable: "orders",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_orders_customer_id",
            schema: OrderingDbContext.Schema,
            table: "orders",
            column: "customer_id");

        migrationBuilder.CreateIndex(
            name: "ix_orders_created_at",
            schema: OrderingDbContext.Schema,
            table: "orders",
            column: "created_at");

        // The deadline sweep of P4.4 asks for the pending orders whose deadline has passed.
        migrationBuilder.CreateIndex(
            name: "ix_orders_order_deadline",
            schema: OrderingDbContext.Schema,
            table: "orders",
            column: "order_deadline");

        migrationBuilder.CreateIndex(
            name: "ix_orders_payment_deadline",
            schema: OrderingDbContext.Schema,
            table: "orders",
            column: "payment_deadline");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.DropTable(name: "order_lines", schema: OrderingDbContext.Schema);
        migrationBuilder.DropTable(name: "orders", schema: OrderingDbContext.Schema);
    }
}
