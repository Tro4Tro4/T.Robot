namespace TRobot.Domain;

/// <summary>One person working on one dish of the menu. Taking the person off keeps the row for a later return.</summary>
public sealed class MealPlanAssignment : ILocalRecord
{
    public const int TaskMaxLength = 80;
    private MealPlanAssignment() { }
    public MealPlanAssignment(Guid eventId, Guid itemId, Guid personId, string? task)
    {
        EventId = Guard.Id(eventId, nameof(eventId)); ItemId = Guard.Id(itemId, nameof(itemId));
        PersonId = Guard.Id(personId, nameof(personId)); Task = ValidateTask(task);
    }
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid EventId { get; private set; }
    public Guid ItemId { get; private set; }
    public Guid PersonId { get; private set; }
    /// <summary>What the person does for the dish; null when it is obvious.</summary>
    public string? Task { get; private set; }
    public bool IsRemoved { get; private set; }
    public int Revision { get; private set; }

    /// <summary>An empty task never erases the one already given: to clear it, take the person off first.</summary>
    public bool Assign(string? task)
    {
        var value = ValidateTask(task);
        if (!IsRemoved && (value is null || value == Task)) return false;
        Task = value; IsRemoved = false; Revision = checked(Revision + 1); return true;
    }
    public bool Remove()
    {
        if (IsRemoved) return false;
        IsRemoved = true; Revision = checked(Revision + 1); return true;
    }
    private static string? ValidateTask(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Trim().Length > TaskMaxLength || text.Any(char.IsControl))
            throw new ArgumentException($"Il compito deve stare su una sola riga, massimo {TaskMaxLength} caratteri.");
        return text.Trim();
    }
}
