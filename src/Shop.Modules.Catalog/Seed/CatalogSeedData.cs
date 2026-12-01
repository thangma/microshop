namespace Shop.Modules.Catalog.Seed;

/// <summary>
/// The development catalogue of docs/CONTRACTS.md section 3: 20 products over four categories, VND
/// prices, stock between 5 and 50. The SKUs are stable, which is what makes <c>seed</c> repeatable.
/// </summary>
internal static class CatalogSeedData
{
    /// <summary>Currency every seed price is quoted in.</summary>
    internal const string Currency = "VND";

    /// <summary>The 20 products, in insertion order.</summary>
    internal static IReadOnlyList<SeedProduct> Products { get; } =
    [
        new("COF-001", "Robusta rang đậm", "Cà phê phin đậm vị, hậu ngọt.", "Coffee", 89000m, 40),
        new("COF-002", "Arabica Cầu Đất", "Hương hoa nhẹ, chua thanh.", "Coffee", 129000m, 25),
        new("COF-003", "Cà phê sữa đá", "Ly cà phê sữa đá truyền thống.", "Coffee", 35000m, 50),
        new("COF-004", "Bạc xỉu", "Nhiều sữa, ít cà phê.", "Coffee", 39000m, 30),
        new("COF-005", "Espresso đôi", "Hai shot, gu đậm.", "Coffee", 45000m, 20),
        new("EQP-001", "Phin nhôm", "Phin pha truyền thống, 1 người.", "Equipment", 45000m, 50),
        new("EQP-002", "Máy pha cầm tay", "Pha espresso khi đi xa.", "Equipment", 890000m, 8),
        new("EQP-003", "Cân điện tử 0.1g", "Cân hạt và nước.", "Equipment", 350000m, 12),
        new("EQP-004", "Bình Moka 6 cup", "Bếp gas hoặc bếp từ.", "Equipment", 620000m, 10),
        new("EQP-005", "Máy xay cầm tay", "Xay mỗi lần một ly.", "Equipment", 750000m, 6),
        new("ACC-001", "Ly sứ 250ml", "Ly dày, giữ nhiệt tốt.", "Accessories", 65000m, 45),
        new("ACC-002", "Túi vải đựng cà phê", "Đựng hạt, thoáng khí.", "Accessories", 39000m, 50),
        new("ACC-003", "Thìa khuấy inox", "Thìa dài 20cm.", "Accessories", 25000m, 40),
        new("ACC-004", "Bộ lọc giấy V60", "100 tờ, size 02.", "Accessories", 55000m, 35),
        new("ACC-005", "Khăn lau quầy bar", "Vải sợi microfiber.", "Accessories", 29000m, 30),
        new("BEA-001", "Hạt Robusta 1kg", "Rang đậm, đóng túi van một chiều.", "Beans", 210000m, 25),
        new("BEA-002", "Hạt Arabica 1kg", "Rang vừa, hương trái cây.", "Beans", 320000m, 18),
        new("BEA-003", "Hạt Culi 1kg", "Hạt tròn, vị đậm.", "Beans", 260000m, 15),
        new("BEA-004", "Hạt Blend 80/20 500g", "Robusta 80, Arabica 20.", "Beans", 145000m, 22),
        new("BEA-005", "Hạt Decaf 250g", "Ít caffeine, uống tối.", "Beans", 99000m, 5),
    ];
}

/// <summary>One row of <see cref="CatalogSeedData"/>.</summary>
/// <param name="Sku">Stable stock keeping unit; the seeder keys on it.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">Long description.</param>
/// <param name="Category">One of the four seed categories.</param>
/// <param name="Price">Price in <see cref="CatalogSeedData.Currency"/>.</param>
/// <param name="OnHand">Initial stock, between 5 and 50.</param>
internal sealed record SeedProduct(
    string Sku,
    string Name,
    string Description,
    string Category,
    decimal Price,
    int OnHand);
