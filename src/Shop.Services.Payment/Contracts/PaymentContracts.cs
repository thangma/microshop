namespace Shop.Services.Payment.Contracts;

/// <summary>Body of <c>PUT /api/v1/payment/mock/behavior</c>; every field is optional.</summary>
/// <param name="Mode">One of <c>success</c>, <c>fail</c>, <c>timeout</c>, <c>random</c>.</param>
/// <param name="FailRate">Probability of failure in <c>random</c> mode, 0 to 1.</param>
/// <param name="DelayMs">How long to wait before answering, 0 to 60000.</param>
public sealed record UpdateMockBehaviorRequest(string? Mode, double? FailRate, int? DelayMs);

/// <summary>The behavior the mock currently uses.</summary>
/// <param name="Mode">Active mode, lower-case.</param>
/// <param name="FailRate">Probability of failure in <c>random</c> mode.</param>
/// <param name="DelayMs">Delay before answering.</param>
public sealed record MockBehaviorDto(string Mode, double FailRate, int DelayMs);

/// <summary>State of one payment, as the admin endpoint reports it.</summary>
/// <param name="OrderId">Order the payment belongs to.</param>
/// <param name="PaymentId">Payment identity.</param>
/// <param name="State">One of <c>Authorized</c>, <c>Failed</c>, <c>Voided</c>.</param>
/// <param name="Amount">Authorized amount.</param>
/// <param name="Currency">Currency.</param>
/// <param name="Reason">Why it failed, when it did.</param>
public sealed record PaymentStateDto(
    Guid OrderId,
    Guid PaymentId,
    string State,
    decimal Amount,
    string Currency,
    string? Reason);
