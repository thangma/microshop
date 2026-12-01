using Shop.Messages.Catalog;
using Shop.Modules.Catalog.Data;
using Wolverine;
using Wolverine.Attributes;

namespace Shop.Modules.Catalog.Tests;

/// <summary>
/// A handler that writes a product, publishes its event and then fails, so the test can prove the
/// outbox really is transactional: neither the row nor the message survives.
/// </summary>
/// <param name="ProductId">Id to write.</param>
/// <param name="Sku">Sku to write.</param>
public sealed record ForceRollbackCommand(Guid ProductId, string Sku);

/// <summary>Handler for <see cref="ForceRollbackCommand"/>; discovered only by the test host.</summary>
public static class ForceRollbackHandler
{
    /// <summary>Writes, publishes, throws.</summary>
    /// <param name="command">Command.</param>
    /// <param name="db">Catalog database.</param>
    /// <param name="messaging">Cascading message context.</param>
    /// <exception cref="InvalidOperationException">Always.</exception>
    [Transactional]
    public static async Task Handle(ForceRollbackCommand command, CatalogDbContext db, IMessageContext messaging)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(messaging);

        DateTimeOffset now = DateTimeOffset.UtcNow;

        db.Products.Add(new Product
        {
            Id = command.ProductId,
            Sku = command.Sku,
            Name = "Rolled back",
            Description = "Never visible",
            Category = "Coffee",
            Price = 1000m,
            Currency = "VND",
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
            Stock = new Stock { ProductId = command.ProductId, OnHand = 1 },
        });

        await messaging.PublishAsync(new ProductUpserted(
            command.ProductId,
            command.Sku,
            "Rolled back",
            "Never visible",
            "Coffee",
            1000m,
            "VND",
            1));

        throw new InvalidOperationException("forced rollback for the outbox test");
    }
}
