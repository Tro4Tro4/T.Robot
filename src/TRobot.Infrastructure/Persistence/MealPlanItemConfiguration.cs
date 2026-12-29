using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TRobot.Domain;

namespace TRobot.Infrastructure.Persistence;

internal sealed class MealPlanItemConfiguration : IEntityTypeConfiguration<MealPlanItem>
{
    public void Configure(EntityTypeBuilder<MealPlanItem> b)
    {
        LocalMapping.Record(b, "MealPlanItems");
        b.Property(x => x.DishName).HasMaxLength(200).IsRequired();
        // A proposal is on the menu at most once; a removed dish can be added again.
        b.HasIndex(x => new { x.EventId, x.ProposalId }).IsUnique().HasFilter("ProposalId IS NOT NULL AND IsRemoved = 0");
        b.HasOne<MealProposal>().WithMany().HasForeignKey(x => new { x.EventId, x.ProposalId })
            .HasPrincipalKey(x => new { x.EventId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.ToTable("MealPlanItems", t => t.HasCheckConstraint("CK_MealPlanItems_Meal", "Meal IN (0,1,2)"));
    }
}
