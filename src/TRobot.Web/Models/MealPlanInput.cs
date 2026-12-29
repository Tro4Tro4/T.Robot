using System.ComponentModel.DataAnnotations;
using TRobot.Domain;

namespace TRobot.Web.Models;

public sealed class MealPlanInput
{
    public Guid EventId { get; set; }
    public Guid Id { get; set; }
    public Guid? ProposalId { get; set; }
    [Range(0, int.MaxValue)] public int Revision { get; set; }
    public DateOnly? Day { get; set; }
    public MealKind? Meal { get; set; }
    public string? DishName { get; set; }
    public List<Guid> PersonIds { get; set; } = [];
    public string? Task { get; set; }
}
