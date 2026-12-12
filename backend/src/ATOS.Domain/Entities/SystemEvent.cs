using ATOS.Domain.Enums;

namespace ATOS.Domain.Entities;

/// <summary>
/// Immutable timestamped event log powering both the Live Event Console and Time-Travel Session Replay.
/// </summary>
public class SystemEvent : BaseEntity
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string TradingDate { get; set; } = DateTime.UtcNow.AddHours(5.5).ToString("yyyy-MM-dd");
    public string IstTimeDisplay { get; set; } = DateTime.UtcNow.AddHours(5.5).ToString("HH:mm:ss");
    public EventCategory Category { get; set; }
    public EventSeverity Severity { get; set; }
    public string Source { get; set; } = string.Empty;
    public string? Symbol { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? PayloadJson { get; set; }
    public string? CorrelationId { get; set; }
}
