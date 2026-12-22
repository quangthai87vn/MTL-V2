namespace MTL.Domain.Sales;

public static class SalePricing
{
    public static decimal LineNet(decimal quantity, decimal price, decimal discount) => quantity * price - discount;
    public static decimal CapDiscount(decimal remaining, decimal amount) => Math.Min(remaining, Math.Max(0, amount));
}
