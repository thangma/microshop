using System.Reflection;
using System.Text.Json;
using Shop.Messages.Cart;
using Shop.Messages.Catalog;
using Shop.Messages.Ordering;
using Shop.Messages.Payment;
using Shouldly;
using Xunit;

namespace Shop.Messages.Tests;

/// <summary>
/// P4.1: docs/CONTRACTS.md section 1 is the wire surface between the modules, and the files under
/// <c>snapshots</c> are that section written down as JSON. Renaming a property, reordering the
/// parameters or dropping a field fails here before it fails a consumer in another process. A new
/// message without a snapshot fails too, so the contract cannot grow silently.
/// </summary>
public sealed class MessageContractTests
{
    private static readonly Guid _orderId = Guid.Parse("0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e6f");
    private static readonly Guid _cartId = Guid.Parse("0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e70");
    private static readonly Guid _productId = Guid.Parse("0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e71");
    private static readonly Guid _secondProductId = Guid.Parse("0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e72");
    private static readonly Guid _paymentId = Guid.Parse("0193f2a0-7b1c-7c3e-9a4e-1f2b3c4d5e73");

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private static readonly string _snapshotDirectory =
        Path.Combine(AppContext.BaseDirectory, "snapshots");

    /// <summary>One sample instance per message, so a snapshot has something to be compared with.</summary>
    private static readonly Dictionary<Type, object> _samples = new()
    {
        [typeof(ProductUpserted)] = new ProductUpserted(
            _productId, "BEA-100", "Arabica 250g", "Medium roast.", "Coffee", 129000m, "VND", 3),
        [typeof(ProductDeleted)] = new ProductDeleted(_productId, 4),
        [typeof(CheckoutLine)] = new CheckoutLine(_productId, 2, 129000m),
        [typeof(CheckoutRequested)] = new CheckoutRequested(
            _orderId,
            _cartId,
            "alice",
            [new CheckoutLine(_productId, 2, 129000m), new CheckoutLine(_secondProductId, 1, 99000m)],
            "WELCOME10",
            357000m,
            35700m,
            321300m,
            "VND"),
        [typeof(OrderedLine)] = new OrderedLine(_productId, 2),
        [typeof(OrderConfirmed)] = new OrderConfirmed(_orderId, "alice", [new OrderedLine(_productId, 2)]),
        [typeof(OrderCancelled)] = new OrderCancelled(_orderId, "alice", "PaymentFailed"),
        [typeof(StockLine)] = new StockLine(_productId, 2),
        [typeof(ReserveStock)] = new ReserveStock(_orderId, [new StockLine(_productId, 2)]),
        [typeof(ReleaseStock)] = new ReleaseStock(_orderId),
        [typeof(StockReserved)] = new StockReserved(_orderId),
        [typeof(StockReservationFailed)] = new StockReservationFailed(
            _orderId, "OutOfStock", [_productId, _secondProductId]),
        [typeof(StockReleased)] = new StockReleased(_orderId),
        [typeof(AuthorizePayment)] = new AuthorizePayment(_orderId, "alice", 321300m, "VND"),
        [typeof(VoidPayment)] = new VoidPayment(_orderId),
        [typeof(PaymentAuthorized)] = new PaymentAuthorized(_orderId, _paymentId, 321300m),
        [typeof(PaymentFailed)] = new PaymentFailed(_orderId, "PaymentFailed"),
    };

    public static TheoryData<string> SnapshotNames
    {
        get
        {
            var data = new TheoryData<string>();

            foreach (string name in SnapshotNamesOnDisk())
            {
                data.Add(name);
            }

            return data;
        }
    }

    [Fact]
    public void EveryMessageHasASnapshotAndASample()
    {
        string[] expected = MessageNames();
        string[] snapshots = SnapshotNamesOnDisk().Order(StringComparer.Ordinal).ToArray();
        string[] samples = _samples.Keys.Select(type => type.Name).Order(StringComparer.Ordinal).ToArray();

        snapshots.ShouldBe(expected.Select(KebabCase).Order(StringComparer.Ordinal).ToArray());
        samples.ShouldBe(expected);
    }

    [Theory]
    [MemberData(nameof(SnapshotNames))]
    public void Message_SerializesToItsSnapshot(string name)
    {
        Type message = Resolve(name);
        string actual = JsonSerializer.Serialize(_samples[message], message, _json);

        actual.ShouldBe(Snapshot(name));
    }

    [Theory]
    [MemberData(nameof(SnapshotNames))]
    public void Snapshot_DeserializesBackToTheSameShape(string name)
    {
        Type message = Resolve(name);
        object? deserialized = JsonSerializer.Deserialize(Snapshot(name), message, _json);

        // Records compare their collections by reference, so the round-trip is asserted on the
        // wire shape: a consumer that reads and writes the snapshot must reproduce it byte for byte.
        deserialized.ShouldNotBeNull();
        JsonSerializer.Serialize(deserialized, message, _json).ShouldBe(Snapshot(name));
    }

    [Fact]
    public void EveryMessageIsASealedRecordInAnAreaNamespace()
    {
        foreach (Type message in Messages())
        {
            message.IsSealed.ShouldBeTrue($"{message.Name} is a message: seal it");
            message.Namespace.ShouldNotBeNull().ShouldStartWith("Shop.Messages.");
            message.GetProperty("EqualityContract", BindingFlags.Instance | BindingFlags.NonPublic)
                .ShouldNotBeNull($"{message.Name} is a message: make it a record");
        }
    }

    private static string[] MessageNames() =>
        Messages().Select(message => message.Name).Order(StringComparer.Ordinal).ToArray();

    private static Type[] Messages() =>
        typeof(CheckoutRequested).Assembly.GetExportedTypes()
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToArray();

    private static Type Resolve(string snapshotName) =>
        _samples.Keys.Single(type => KebabCase(type.Name) == snapshotName);

    private static string[] SnapshotNamesOnDisk() =>
        Directory.EnumerateFiles(_snapshotDirectory, "*.json")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .ToArray();

    private static string Snapshot(string name) =>
        File.ReadAllText(Path.Combine(_snapshotDirectory, name + ".json")).Trim();

    private static string KebabCase(string name) =>
        string.Concat(name.Select((character, index) =>
            char.IsUpper(character) && index > 0
                ? "-" + char.ToLowerInvariant(character)
                : char.ToLowerInvariant(character).ToString()));
}
