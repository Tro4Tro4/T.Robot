using System.ComponentModel.DataAnnotations;

namespace TRobot.Web.Models;

public sealed class EventClosureInput
{
    [Required] public Guid EventId { get; set; }
    [Required, Range(0, int.MaxValue)] public int? Revision { get; set; }
    public bool Confirmed { get; set; }
}

public sealed class EventFarewellInput
{
    [Required] public Guid EventId { get; set; }
    [Required] public Guid OperationId { get; set; }
    // Browsers submit CRLF: the service applies the exact limit after normalization.
    [Required, StringLength(1200)] public string Body { get; set; } = "";
}
