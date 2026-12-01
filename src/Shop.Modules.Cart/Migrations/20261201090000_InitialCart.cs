using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shop.Modules.Cart.Data;

namespace Shop.Modules.Cart.Migrations;

/// <summary>
/// Creates the four Cart tables of docs/ARCHITECTURE.md section 4. Written by hand (no SDK in the
/// authoring sandbox, docs/QUESTIONS.md Q2); the integration tests apply it to a real PostgreSQL
/// container before they exercise the endpoints, so a wrong migration fails Gate A.
/// </summary>
[DbContext(typeof(CartDbContext))]
[Migration("20261201090000_InitialCart")]
public sealed class InitialCart : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.EnsureSchema(name: CartDbContext.Schema);

        migrationBuilder.CreateTable(
            name: "carts",
            schema: CartDbContext.Schema,
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                customer_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                discount_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
            },
            constraints: table => table.PrimaryKey("pk_carts", x => x.id));

        migrationBuilder.CreateTable(
            name: "cart_items",
            schema: CartDbContext.Schema,
            columns: table => new
            {
                cart_id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                sku = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                unit_price = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                quantity = table.Column<int>(type: "integer", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_cart_items", x => new { x.cart_id, x.product_id });
                table.ForeignKey(
                    name: "fk_cart_items_carts_cart_id",
                    column: x => x.cart_id,
                    principalSchema: CartDbContext.Schema,
                    principalTable: "carts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "discount_codes",
            schema: CartDbContext.Schema,
            columns: table => new
            {
                code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                value = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                min_subtotal = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
            },
            constraints: table => table.PrimaryKey("pk_discount_codes", x => x.code));

        migrationBuilder.CreateTable(
            name: "idempotency_keys",
            schema: CartDbContext.Schema,
            columns: table => new
            {
                key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                customer_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                order_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
            },
            constraints: table => table.PrimaryKey("pk_idempotency_keys", x => x.key));

        migrationBuilder.CreateIndex(
            name: "ux_carts_customer_id",
            schema: CartDbContext.Schema,
            table: "carts",
            column: "customer_id",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.DropTable(name: "idempotency_keys", schema: CartDbContext.Schema);
        migrationBuilder.DropTable(name: "discount_codes", schema: CartDbContext.Schema);
        migrationBuilder.DropTable(name: "cart_items", schema: CartDbContext.Schema);
        migrationBuilder.DropTable(name: "carts", schema: CartDbContext.Schema);
    }
}
