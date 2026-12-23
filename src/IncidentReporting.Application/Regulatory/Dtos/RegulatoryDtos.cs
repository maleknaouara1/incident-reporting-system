namespace IncidentReporting.Application.Regulatory.Dtos;

public class RegulatoryCaseDto
{
    public Guid IncidentId { get; set; }
    public string IncidentTitle { get; set; } = string.Empty;
    public DateTime AwareAtUtc { get; set; }
    public string Reason { get; set; } = string.Empty;
    public Guid DeclaredByUserId { get; set; }
    public DateTime? WithdrawnAtUtc { get; set; }
    public string? WithdrawnReason { get; set; }
    public List<RegulatoryStepDto> Steps { get; set; } = new();
}

public class RegulatoryStepDto
{
    public RegulatoryStep Step { get; set; }
    public DateTime DueAtUtc { get; set; }
    public DateTime? SentAtUtc { get; set; }
    public string? Reference { get; set; }
    public bool IsLate { get; set; }
}

public class DeclareRegulatoryCaseRequest
{
    // When the organisation became aware; defaults to now, never in the future
    public DateTime? AwareAtUtc { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public class RecordRegulatoryStepRequest
{
    public RegulatoryStep Step { get; set; }
    public DateTime? SentAtUtc { get; set; }
    // Reference given by the authority (CSIRT)
    public string? Reference { get; set; }
}

public class WithdrawRegulatoryCaseRequest
{
    public string Reason { get; set; } = string.Empty;
}
