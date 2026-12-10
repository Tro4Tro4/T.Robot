using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TRobot.Domain;

namespace TRobot.Infrastructure.Persistence;

internal sealed class AccommodationRateConfiguration : IEntityTypeConfiguration<AccommodationRate>
{
    public void Configure(EntityTypeBuilder<AccommodationRate> b)
    {
        LocalMapping.Record(b, "AccommodationRates");
        b.HasIndex(x => new { x.EventId, x.Nights }).IsUnique();
        b.Property(x => x.Amount).HasPrecision(12, 2);
        b.ToTable("AccommodationRates", t => t.HasCheckConstraint("CK_AccommodationRates_Nights", "Nights BETWEEN 1 AND 30"));
    }
}

internal sealed class AccommodationPricingSettingsConfiguration : IEntityTypeConfiguration<AccommodationPricingSettings>
{
    public void Configure(EntityTypeBuilder<AccommodationPricingSettings> b)
    {
        LocalMapping.Record(b, "AccommodationPricingSettings");
        b.HasIndex(x => x.EventId).IsUnique();
        b.Property(x => x.ChildPercent).HasDefaultValue(50);
        b.Property(x => x.TouristTaxPerNight).HasPrecision(12, 2).HasDefaultValue(0m);
        b.Property(x => x.EnergyPerApartmentNight).HasPrecision(12, 2).HasDefaultValue(0m);
        b.ToTable("AccommodationPricingSettings", t => t.HasCheckConstraint("CK_AccommodationPricingSettings_ChildPercent", "ChildPercent BETWEEN 0 AND 100"));
    }
}
