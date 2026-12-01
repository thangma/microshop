namespace Shop.Services.Payment.Data;

/// <summary>
/// One authorization attempt for an order, table <c>payment.payments</c>. The order id is the
/// primary key, so a replayed <c>AuthorizePayment</c> answers with the payment it already made
/// instead of charging twice (docs/CONTRACTS.md section 1: idempotent per order).
/// </summary>
internal sealed class PaymentRecord
{
    public Guid OrderId { get; set; }

    public Guid PaymentId { get; set; }

    public string CustomerId { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    public string Currency { get; set; } = "VND";

    public PaymentState State { get; set; }

    public string? Reason { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Where a payment stands. <c>Voided</c> is only reachable from <c>Authorized</c>.</summary>
internal enum PaymentState
{
    Authorized,

    Failed,

    Voided,
}
