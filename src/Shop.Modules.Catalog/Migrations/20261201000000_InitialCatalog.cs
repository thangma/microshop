using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shop.Modules.Catalog.Data;

namespace Shop.Modules.Catalog.Migrations;

/// <summary>
/// Creates <c>catalog.products</c> and <c>catalog.stock</c>. Written by hand (no SDK in the
/// authoring sandbox, docs/QUESTIONS.md Q2); the integration tests apply it to a real PostgreSQL
/// container before they exercise the endpoints, so a wrong migration fails Gate A.
/// </summary>
[DbContext(typeof(CatalogDbContext))]
[Migration("20261201000000_InitialCatalog")]
public sealed class InitialCatalog : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.EnsureSchema(name: CatalogDbContext.Schema);

        migrationBuilder.CreateTable(
            name: "products",
            schema: CatalogDbContext.Schema,
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                sku = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                price = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
            },
            constraints: table => table.PrimaryKey("pk_products", x => x.id));

        migrationBuilder.CreateTable(
            name: "stock",
            schema: CatalogDbContext.Schema,
            columns: table => new
            {
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                on_hand = table.Column<int>(type: "integer", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock", x => x.product_id);
                table.ForeignKey(
                    name: "fk_stock_products_product_id",
                    column: x => x.product_id,
                    principalSchema: CatalogDbContext.Schema,
                    principalTable: "products",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_products_category",
            schema: CatalogDbContext.Schema,
            table: "products",
            column: "category");

        migrationBuilder.CreateIndex(
            name: "ux_products_sku",
            schema: CatalogDbContext.Schema,
            table: "products",
            column: "sku",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.DropTable(name: "stock", schema: CatalogDbContext.Schema);
        migrationBuilder.DropTable(name: "products", schema: CatalogDbContext.Schema);
    }
}
