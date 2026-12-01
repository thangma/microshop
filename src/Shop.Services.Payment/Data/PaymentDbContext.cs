using Microsoft.EntityFrameworkCore;

namespace Shop.Services.Payment.Data;

/// <summary>
/// Payment persistence. The service owns schema <c>payment</c> and the Wolverine outbox in schema
/// <c>wolverine_payment</c> (docs/ARCHITECTURE.md section 5), both created by
/// <c>deploy/postgres/init/01-init.sh</c> for the compose stack.
/// </summary>
public sealed class PaymentDbContext(DbContextOptions<PaymentDbContext> options) : DbContext(options)
{
    /// <summary>Schema owned by this service.</summary>
    public const string Schema = "payment";

    /// <summary>Schema holding this service's Wolverine tables.</summary>
    public const string MessagingSchema = "wolverine_payment";

    internal DbSet<PaymentRecord> Payments => Set<PaymentRecord>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<PaymentRecord>(payment =>
        {
            payment.ToTable("payments");
            payment.HasKey(entity => entity.OrderId);
            payment.Property(entity => entity.OrderId).HasColumnName("order_id").ValueGeneratedNever();
            payment.Property(entity => entity.PaymentId).HasColumnName("payment_id").ValueGeneratedNever();
            payment.Property(entity => entity.CustomerId).HasColumnName("customer_id").HasMaxLength(128).IsRequired();
            payment.Property(entity => entity.Amount).HasColumnName("amount").HasColumnType("numeric(18,2)");
            payment.Property(entity => entity.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
            payment.Property(entity => entity.State).HasColumnName("state").HasMaxLength(16).HasConversion<string>();
            payment.Property(entity => entity.Reason).HasColumnName("reason").HasMaxLength(64);
            payment.Property(entity => entity.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz");
            payment.Property(entity => entity.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz");
        });
    }
}
