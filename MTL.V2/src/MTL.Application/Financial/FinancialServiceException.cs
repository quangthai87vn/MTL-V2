namespace MTL.Application.Financial;

public sealed class FinancialServiceException(
    string code,
    string message,
    Exception? innerException = null) : InvalidOperationException(message, innerException)
{
    public string Code { get; } = code;
}
