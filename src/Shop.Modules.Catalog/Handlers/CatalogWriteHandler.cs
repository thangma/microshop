using Microsoft.EntityFrameworkCore;
using Shop.Messages.Catalog;
using Shop.Modules.Catalog.Commands;
using Shop.Modules.Catalog.Data;
using Wolverine;
using Wolverine.Attributes;

namespace Shop.Modules.Catalog.Handlers;

/// <summary>
/// The write side of Catalog. Every state change goes through Wolverine so the row and the outgoing
/// event commit in one transaction (CONVENTIONS section 5): the handler never calls
/// <c>SaveChanges</c> itself, the transactional middleware does it after the handler returns.
/// </summary>
public static class CatalogWriteHandler
{
    /// <summary>Creates a product. A duplicate SKU returns <c>null</c> and publishes nothing.</summary>
    /// <param name="command">Validated command.</param>
    /// <param name="db">Catalog database.</param>
    /// <param name="messaging">Cascading message context.</param>
    /// <returns>The created product, or <c>null</c> on a duplicate SKU.</returns>
    [Transactional(typeof(CatalogDbContext))]
    public static async Task<ProductWriteResult> Handle(
        CreateProductCommand command,
        CatalogDbContext db,
        IMessageContext messaging)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(messaging);

        bool skuTaken = await db.Products
            .AsNoTracking()
            .AnyAsync(product => product.Sku == command.Sku)
            .ConfigureAwait(false);

        if (skuTaken)
        {
            return new ProductWriteResult(null);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var id = Guid.CreateVersion7();

        var product = new Product
        {
            Id = id,
            Sku = command.Sku,
            Name = command.Name,
            Description = command.Description,
            Category = command.Category,
            Price = command.Price,
            Currency = command.Currency,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
            Stock = new Stock { ProductId = id, OnHand = command.OnHand },
        };

        db.Products.Add(product);

        await messaging.PublishAsync(Upserted(product)).ConfigureAwait(false);

        return new ProductWriteResult(ProductMapping.ToDto(product));
    }

    /// <summary>Changes a product and bumps its version.</summary>
    /// <param name="command">Validated command.</param>
    /// <param name="db">Catalog database.</param>
    /// <param name="messaging">Cascading message context.</param>
    /// <returns>The changed product, or <c>null</c> when it does not exist.</returns>
    [Transactional(typeof(CatalogDbContext))]
    public static async Task<ProductWriteResult> Handle(
        UpdateProductCommand command,
        CatalogDbContext db,
        IMessageContext messaging)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(messaging);

        Product? product = await db.Products
            .Include(entity => entity.Stock)
            .FirstOrDefaultAsync(entity => entity.Id == command.Id)
            .ConfigureAwait(false);

        if (product is null)
        {
            return new ProductWriteResult(null);
        }

        product.Name = command.Name;
        product.Description = command.Description;
        product.Category = command.Category;
        product.Price = command.Price;
        product.Currency = command.Currency;
        product.Version++;
        product.UpdatedAt = DateTimeOffset.UtcNow;

        await messaging.PublishAsync(Upserted(product)).ConfigureAwait(false);

        return new ProductWriteResult(ProductMapping.ToDto(product));
    }

    /// <summary>Deletes a product.</summary>
    /// <param name="command">Command.</param>
    /// <param name="db">Catalog database.</param>
    /// <param name="messaging">Cascading message context.</param>
    /// <returns>The deleted product's id, or <c>null</c> when it does not exist.</returns>
    [Transactional(typeof(CatalogDbContext))]
    public static async Task<ProductWriteResult> Handle(
        DeleteProductCommand command,
        CatalogDbContext db,
        IMessageContext messaging)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(messaging);

        Product? product = await db.Products
            .FirstOrDefaultAsync(entity => entity.Id == command.Id)
            .ConfigureAwait(false);

        if (product is null)
        {
            return new ProductWriteResult(null);
        }

        db.Products.Remove(product);

        // The row is gone, so the deletion carries the next version number.
        await messaging.PublishAsync(new ProductDeleted(product.Id, product.Version + 1)).ConfigureAwait(false);

        return new ProductWriteResult(ProductMapping.ToDto(product));
    }

    /// <summary>
    /// Sets the stock on hand. Stock is not part of the product event, so this handler saves
    /// directly and publishes nothing.
    /// </summary>
    /// <param name="command">Validated command.</param>
    /// <param name="db">Catalog database.</param>
    /// <returns>The product after the change, or <c>null</c> when it does not exist.</returns>
    public static async Task<ProductWriteResult> Handle(UpdateStockCommand command, CatalogDbContext db)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(db);

        Product? product = await db.Products
            .Include(entity => entity.Stock)
            .FirstOrDefaultAsync(entity => entity.Id == command.Id)
            .ConfigureAwait(false);

        if (product is null)
        {
            return new ProductWriteResult(null);
        }

        product.Stock ??= new Stock { ProductId = product.Id };
        product.Stock.OnHand = command.OnHand;
        product.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync().ConfigureAwait(false);

        return new ProductWriteResult(ProductMapping.ToDto(product));
    }

    private static ProductUpserted Upserted(Product product) => new(
        product.Id,
        product.Sku,
        product.Name,
        product.Description,
        product.Category,
        product.Price,
        product.Currency,
        product.Version);
}
