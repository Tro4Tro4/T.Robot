namespace TRobot.Domain;

/// <summary>A dish the organizers put on the menu. Proposals and votes stay untouched when it changes or moves.</summary>
public sealed class MealPlanItem : ILocalRecord
{
    private MealPlanItem() { }
    public MealPlanItem(Guid eventId, Guid id, Guid? proposalId, DateOnly day, MealKind meal, string dishName)
    {
        EventId = Guard.Id(eventId, nameof(eventId)); Id = Guard.Id(id, nameof(id));
        ProposalId = proposalId is { } source ? Guard.Id(source, nameof(proposalId)) : null;
        Apply(day, meal, dishName);
    }
    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    /// <summary>Null when the organizers added the dish themselves.</summary>
    public Guid? ProposalId { get; private set; }
    public DateOnly Day { get; private set; }
    public MealKind Meal { get; private set; }
    public string DishName { get; private set; } = null!;
    public bool IsRemoved { get; private set; }
    public int Revision { get; private set; }

    public bool Update(DateOnly day, MealKind meal, string dishName)
    {
        if (IsRemoved) throw new InvalidOperationException("Il piatto è già stato tolto dal menu.");
        var before = (Day, Meal, DishName);
        Apply(day, meal, dishName);
        if (before == (Day, Meal, DishName)) return false;
        Revision = checked(Revision + 1); return true;
    }
    public void Remove()
    {
        if (IsRemoved) throw new InvalidOperationException("Il piatto è già stato tolto dal menu.");
        IsRemoved = true; Revision = checked(Revision + 1);
    }
    private void Apply(DateOnly day, MealKind meal, string dishName)
    {
        if (day == default || !Enum.IsDefined(meal)) throw new ArgumentException("Giorno o pasto non valido.");
        DishName = MealProposal.ValidateDish(dishName); Day = day; Meal = meal;
    }
}
