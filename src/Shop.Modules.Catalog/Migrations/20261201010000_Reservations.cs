using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shop.Modules.Catalog.Data;

namespace Shop.Modules.Catalog.Migrations;

/// <summary>
/// Creates <c>catalog.reservations</c>, the table that holds stock for an order until the order is
/// confirmed (the hold becomes <c>Committed</c> and on-hand drops) or cancelled (it becomes
/// <c>Released</c>). Written by hand, like the initial migration (docs/QUESTIONS.md Q2), and applied
/// by the integration tests to a real PostgreSQL container.
/// </summary>
[DbContext(typeof(CatalogDbContext))]
[Migration("20261201010000_Reservations")]
public sealed class Reservations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.CreateTable(
            name: "reservations",
            schema: CatalogDbContext.Schema,
            columns: table => new
            {
                order_id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<int>(type: "integer", nullable: false),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
            },
            constraints: table =>
            {
                // One row per (order, product): the reservation table itself is the idempotency key.
                table.PrimaryKey("pk_reservations", x => new { x.order_id, x.product_id });
                table.CheckConstraint(
                    "ck_reservations_state",
                    "state in ('Reserved', 'Committed', 'Released')");
                table.ForeignKey(
                    name: "fk_reservations_products_product_id",
                    column: x => x.product_id,
                    principalSchema: CatalogDbContext.Schema,
                    principalTable: "products",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_reservations_order_id",
            schema: CatalogDbContext.Schema,
            table: "reservations",
            column: "order_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.DropTable(name: "reservations", schema: CatalogDbContext.Schema);
    }
}
