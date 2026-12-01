using Microsoft.EntityFrameworkCore;

namespace Shop.Modules.Ordering.Data;

/// <summary>Ordering persistence. Schema name equals the module name (CONVENTIONS section 6).</summary>
public sealed class OrderingDbContext(DbContextOptions<OrderingDbContext> options) : DbContext(options)
{
    /// <summary>Database schema owned by this module.</summary>
    public const string Schema = "ordering";

    internal DbSet<Order> Orders => Set<Order>();

    internal DbSet<OrderLine> OrderLines => Set<OrderLine>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Order>(order =>
        {
            order.ToTable("orders");
            order.HasKey(entity => entity.Id);
            order.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
            order.Property(entity => entity.CustomerId).HasColumnName("customer_id").HasMaxLength(128).IsRequired();
            order.Property(entity => entity.Status).HasColumnName("status").HasMaxLength(16).HasConversion<string>();
            order.Property(entity => entity.CancelReason).HasColumnName("cancel_reason").HasMaxLength(32);
            order.Property(entity => entity.Subtotal).HasColumnName("subtotal").HasColumnType("numeric(18,2)");
            order.Property(entity => entity.DiscountAmount).HasColumnName("discount_amount").HasColumnType("numeric(18,2)");
            order.Property(entity => entity.Total).HasColumnName("total").HasColumnType("numeric(18,2)");
            order.Property(entity => entity.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
            order.Property(entity => entity.OrderDeadline).HasColumnName("order_deadline").HasColumnType("timestamptz");
            order.Property(entity => entity.PaymentDeadline).HasColumnName("payment_deadline").HasColumnType("timestamptz");
            order.Property(entity => entity.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            order.Property(entity => entity.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            order.HasMany(entity => entity.Lines)
                .WithOne(line => line.Order)
                .HasForeignKey(line => line.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            order.HasIndex(entity => entity.CustomerId).HasDatabaseName("ix_orders_customer_id");
            order.HasIndex(entity => entity.OrderDeadline).HasDatabaseName("ix_orders_order_deadline");
            order.HasIndex(entity => entity.PaymentDeadline).HasDatabaseName("ix_orders_payment_deadline");
            order.HasIndex(entity => entity.CreatedAt).HasDatabaseName("ix_orders_created_at");
        });

        modelBuilder.Entity<OrderLine>(line =>
        {
            line.ToTable("order_lines");
            line.HasKey(entity => new { entity.OrderId, entity.ProductId });
            line.Property(entity => entity.OrderId).HasColumnName("order_id").ValueGeneratedNever();
            line.Property(entity => entity.ProductId).HasColumnName("product_id").ValueGeneratedNever();
            line.Property(entity => entity.Quantity).HasColumnName("quantity");
            line.Property(entity => entity.UnitPrice).HasColumnName("unit_price").HasColumnType("numeric(18,2)");
        });
    }
}
