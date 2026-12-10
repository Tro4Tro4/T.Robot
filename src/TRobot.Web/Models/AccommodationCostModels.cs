using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace TRobot.Web.Models;

public sealed class AccommodationRateForm
{
    [BindRequired] public Guid EventId { get; set; }
    [Required, Range(1, 30)] public int? Nights { get; set; }
    [Required, StringLength(20), RegularExpression(AccountingInput.AmountPattern)] public string Amount { get; set; } = "";
    public bool Confirmed { get; set; }
}

public sealed class AccommodationChildPercentForm
{
    [BindRequired] public Guid EventId { get; set; }
    [Required, Range(0, 100)] public int? ChildPercent { get; set; }
    [BindRequired] public int Revision { get; set; }
    public bool Confirmed { get; set; }
}

public sealed class AccommodationChargesForm
{
    [BindRequired] public Guid EventId { get; set; }
    [Required, StringLength(20), RegularExpression(AccountingInput.AmountPattern)] public string TouristTax { get; set; } = "";
    [Required, StringLength(20), RegularExpression(AccountingInput.AmountPattern)] public string Energy { get; set; } = "";
    [BindRequired] public int Revision { get; set; }
    public bool Confirmed { get; set; }
}
