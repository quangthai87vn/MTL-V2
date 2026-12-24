namespace MTL.Domain.Integrations;

public sealed record BotOptions(
    bool Sale = true, bool Intake = true, bool Ready = true, bool Pickup = true,
    bool Payment = true, bool Cancel = true, bool Trade = true,
    bool Customer = false, bool Phone = false, bool Mask = true, bool Products = true,
    bool Services = true, bool Money = true, bool Sources = true, bool Staff = true, bool Link = true,
    bool Daily = false, string DailyTime = "21:00", DateOnly? DailyFrom = null, bool Edit = true)
{
    public bool Allows(string kind) => kind switch
    {
        "Sale" => Sale, "Intake" => Intake, "Ready" => Ready, "Pickup" => Pickup,
        "Payment" => Payment, "Cancel" => Cancel, "Trade" => Trade, "Daily" => Daily, "Edit" => Edit, _ => false
    };
}

public sealed class StaffBot
{
    public Guid CompanyId { get; set; }
    public Guid Hook { get; set; } = Guid.NewGuid();
    public Guid Revision { get; set; } = Guid.NewGuid();
    public Guid Destination { get; set; } = Guid.NewGuid();
    public string Credentials { get; set; } = "";
    public string BotId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Plan { get; set; } = "";
    public bool Groups { get; set; }
    public bool Connected { get; set; }
    public DateTimeOffset Checked { get; set; }
    public string? Code { get; set; }
    public DateTimeOffset? Expires { get; set; }
    public string? Candidate { get; set; }
    public string? CandidateName { get; set; }
    public string? Chat { get; set; }
    public string? GroupName { get; set; }
    public bool Tested { get; set; }
    public bool Enabled { get; set; }
    public BotOptions Options { get; set; } = new();
}

public sealed class BotMessage
{
    public long Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid Destination { get; set; }
    public Guid DocumentId { get; set; }
    public string EventKey { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Number { get; set; } = "";
    public string Actor { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string Payload { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public int Attempts { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset Due { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? Sent { get; set; }
    public string? MessageId { get; set; }
    public string? Error { get; set; }
    public int? ApiCode { get; set; }
    public string? Detail { get; set; }
}
