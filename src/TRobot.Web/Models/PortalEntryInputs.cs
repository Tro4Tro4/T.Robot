using System.ComponentModel.DataAnnotations;
using TRobot.Domain;

namespace TRobot.Web.Models;

public sealed class MealProposalForm
{
    public Guid EventId { get; set; }
    public Guid Id { get; set; }
    public Guid? PersonId { get; set; }
    public DateOnly? Day { get; set; }
    public MealKind? Meal { get; set; }
    public string? DishName { get; set; }
    public bool OffersToCook { get; set; }
}

public sealed class MealBallotForm
{
    public Guid EventId { get; set; }
    public Guid PersonId { get; set; }
    public Guid OperationId { get; set; }
    public Guid CycleId { get; set; }
    [Range(0, int.MaxValue)] public int CycleRevision { get; set; }
    [Range(0, int.MaxValue)] public int BallotRevision { get; set; }
    [Required, StringLength(64)] public string EligibilityFingerprint { get; set; } = "";
    public DateOnly Day { get; set; }
    public MealKind Meal { get; set; }
    public Guid[] EntryIds { get; set; } = [];
}

public sealed class FamilyAttendanceForm
{
    public Guid EventId { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid[] PersonIds { get; set; } = [];
    public ParticipationStatus? Status { get; set; }
    public DateOnly? Arrival { get; set; }
    public int? Days { get; set; }
    [StringLength(64)] public string? Snapshot { get; set; }
    public bool Confirmed { get; set; }
}
