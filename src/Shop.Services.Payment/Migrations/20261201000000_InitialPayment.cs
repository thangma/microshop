using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shop.Services.Payment.Data;

namespace Shop.Services.Payment.Migrations;

/// <summary>
/// Creates <c>payment.payments</c>. Written by hand (docs/QUESTIONS.md Q2), applied by the service at
/// start-up and by the integration tests against a real PostgreSQL container.
/// </summary>
[DbContext(typeof(PaymentDbContext))]
[Migration("20261201000000_InitialPayment")]
public sealed class InitialPayment : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.EnsureSchema(name: PaymentDbContext.Schema);

        migrationBuilder.CreateTable(
            name: "payments",
            schema: PaymentDbContext.Schema,
            columns: table => new
            {
                order_id = table.Column<Guid>(type: "uuid", nullable: false),
                payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                customer_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_payments", x => x.order_id);
                table.CheckConstraint(
                    "ck_payments_state",
                    "state in ('Authorized', 'Failed', 'Voided')");
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.DropTable(name: "payments", schema: PaymentDbContext.Schema);
    }
}
