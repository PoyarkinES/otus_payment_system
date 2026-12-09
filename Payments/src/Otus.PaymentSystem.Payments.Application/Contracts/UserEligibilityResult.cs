namespace Otus.PaymentSystem.Payments.Application.Contracts;

public sealed record UserEligibilityResult(bool Exists, bool Eligible, string? Status);
