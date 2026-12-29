using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TRobot.Domain;

namespace TRobot.Infrastructure.Persistence;

internal sealed class MealPlanAssignmentConfiguration : IEntityTypeConfiguration<MealPlanAssignment>
{
    public void Configure(EntityTypeBuilder<MealPlanAssignment> b)
    {
        LocalMapping.Record(b, "MealPlanAssignments");
        b.Property(x => x.Task).HasMaxLength(MealPlanAssignment.TaskMaxLength);
        b.HasIndex(x => new { x.ItemId, x.PersonId }).IsUnique();
        b.HasOne<MealPlanItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<EventParticipant>().WithMany().HasForeignKey(x => new { x.EventId, x.PersonId }).OnDelete(DeleteBehavior.Restrict);
    }
}
