using Microsoft.EntityFrameworkCore;

namespace Shop.Modules.Cart.Data;

/// <summary>Cart persistence. Schema name equals the module name (CONVENTIONS section 6).</summary>
public sealed class CartDbContext(DbContextOptions<CartDbContext> options) : DbContext(options)
{
    /// <summary>Database schema owned by this module.</summary>
    public const string Schema = "cart";

    internal DbSet<ShoppingCart> Carts => Set<ShoppingCart>();

    internal DbSet<CartItem> Items => Set<CartItem>();

    internal DbSet<DiscountCode> DiscountCodes => Set<DiscountCode>();

    internal DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<ShoppingCart>(cart =>
        {
            cart.ToTable("carts");
            cart.HasKey(entity => entity.Id);
            cart.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
            cart.Property(entity => entity.CustomerId).HasColumnName("customer_id").HasMaxLength(128).IsRequired();
            cart.Property(entity => entity.Status).HasColumnName("status").HasMaxLength(16).HasConversion<string>().IsRequired();
            cart.Property(entity => entity.DiscountCode).HasColumnName("discount_code").HasMaxLength(32);
            cart.Property(entity => entity.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            cart.Property(entity => entity.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            cart.HasIndex(entity => entity.CustomerId).IsUnique().HasDatabaseName("ux_carts_customer_id");
            cart.HasMany(entity => entity.Items)
                .WithOne(item => item.Cart)
                .HasForeignKey(item => item.CartId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CartItem>(item =>
        {
            item.ToTable("cart_items");
            item.HasKey(entity => new { entity.CartId, entity.ProductId });
            item.Property(entity => entity.CartId).HasColumnName("cart_id").ValueGeneratedNever();
            item.Property(entity => entity.ProductId).HasColumnName("product_id").ValueGeneratedNever();
            item.Property(entity => entity.Sku).HasColumnName("sku").HasMaxLength(64).IsRequired();
            item.Property(entity => entity.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            item.Property(entity => entity.UnitPrice).HasColumnName("unit_price").HasColumnType("numeric(18,2)");
            item.Property(entity => entity.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
            item.Property(entity => entity.Quantity).HasColumnName("quantity");
        });

        modelBuilder.Entity<DiscountCode>(code =>
        {
            code.ToTable("discount_codes");
            code.HasKey(entity => entity.Code);
            code.Property(entity => entity.Code).HasColumnName("code").HasMaxLength(32).ValueGeneratedNever();
            code.Property(entity => entity.Kind).HasColumnName("kind").HasMaxLength(16).HasConversion<string>().IsRequired();
            code.Property(entity => entity.Value).HasColumnName("value").HasColumnType("numeric(18,2)");
            code.Property(entity => entity.MinSubtotal).HasColumnName("min_subtotal").HasColumnType("numeric(18,2)");
            code.Property(entity => entity.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        });

        modelBuilder.Entity<IdempotencyKey>(key =>
        {
            key.ToTable("idempotency_keys");
            key.HasKey(entity => entity.Key);
            key.Property(entity => entity.Key).HasColumnName("key").HasMaxLength(128).ValueGeneratedNever();
            key.Property(entity => entity.CustomerId).HasColumnName("customer_id").HasMaxLength(128).IsRequired();
            key.Property(entity => entity.OrderId).HasColumnName("order_id").ValueGeneratedNever();
            key.Property(entity => entity.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
        });
    }
}
