using Microsoft.EntityFrameworkCore;

namespace Shop.Modules.Catalog.Data;

/// <summary>Catalog persistence. Schema name equals the module name (CONVENTIONS section 6).</summary>
public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options)
{
    /// <summary>Database schema owned by this module.</summary>
    public const string Schema = "catalog";

    internal DbSet<Product> Products => Set<Product>();

    internal DbSet<Stock> Stocks => Set<Stock>();

    internal DbSet<Reservation> Reservations => Set<Reservation>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Product>(product =>
        {
            product.ToTable("products");
            product.HasKey(entity => entity.Id);
            product.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
            product.Property(entity => entity.Sku).HasColumnName("sku").HasMaxLength(64).IsRequired();
            product.Property(entity => entity.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            product.Property(entity => entity.Description).HasColumnName("description")
                .HasMaxLength(2000).IsRequired();
            product.Property(entity => entity.Category).HasColumnName("category").HasMaxLength(64).IsRequired();
            product.Property(entity => entity.Price).HasColumnName("price").HasColumnType("numeric(18,2)");
            product.Property(entity => entity.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
            product.Property(entity => entity.Version).HasColumnName("version");
            product.Property(entity => entity.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            product.Property(entity => entity.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            product.HasIndex(entity => entity.Sku).IsUnique().HasDatabaseName("ux_products_sku");
            product.HasIndex(entity => entity.Category).HasDatabaseName("ix_products_category");
            product.HasOne(entity => entity.Stock)
                .WithOne(stock => stock.Product)
                .HasForeignKey<Stock>(stock => stock.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Stock>(stock =>
        {
            stock.ToTable("stock");
            stock.HasKey(entity => entity.ProductId);
            stock.Property(entity => entity.ProductId).HasColumnName("product_id").ValueGeneratedNever();
            stock.Property(entity => entity.OnHand).HasColumnName("on_hand");
        });

        modelBuilder.Entity<Reservation>(reservation =>
        {
            reservation.ToTable("reservations");
            reservation.HasKey(entity => new { entity.OrderId, entity.ProductId });
            reservation.Property(entity => entity.OrderId).HasColumnName("order_id").ValueGeneratedNever();
            reservation.Property(entity => entity.ProductId).HasColumnName("product_id").ValueGeneratedNever();
            reservation.Property(entity => entity.Quantity).HasColumnName("quantity");
            reservation.Property(entity => entity.State).HasColumnName("state")
                .HasMaxLength(16)
                .HasConversion<string>();
            reservation.Property(entity => entity.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            reservation.Property(entity => entity.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
            reservation.HasIndex(entity => entity.OrderId).HasDatabaseName("ix_reservations_order_id");
            reservation.HasOne<Product>()
                .WithMany()
                .HasForeignKey(entity => entity.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
