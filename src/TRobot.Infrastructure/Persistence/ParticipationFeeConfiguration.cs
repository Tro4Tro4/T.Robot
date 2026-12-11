using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TRobot.Domain;

namespace TRobot.Infrastructure.Persistence;

internal sealed class ParticipationFeeSettingsConfiguration : IEntityTypeConfiguration<ParticipationFeeSettings>
{
    public void Configure(EntityTypeBuilder<ParticipationFeeSettings> b)
    {
        LocalMapping.Record(b, "ParticipationFeeSettings");
        b.HasIndex(x => x.EventId).IsUnique();
        b.Property(x => x.AdultAmount).HasPrecision(12, 2);
        b.Property(x => x.ChildAmount).HasPrecision(12, 2);
    }
}
