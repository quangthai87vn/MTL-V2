using MTL.Application.Financial;

namespace MTL.Infrastructure.Financial;

internal sealed class SystemFinancialClock : IFinancialClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

internal static class FinancialBusinessTime
{
    private static readonly TimeZoneInfo BusinessTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    public static DateOnly ToBusinessDate(DateTimeOffset timestamp) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timestamp, BusinessTimeZone).DateTime);
}
