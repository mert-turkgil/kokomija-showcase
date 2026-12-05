using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kokomija.Data.Configurations
{
    public class StaffActionConfiguration : IEntityTypeConfiguration<StaffAction>
    {
        public void Configure(EntityTypeBuilder<StaffAction> builder)
        {
            builder.HasKey(x => x.Id);
            // The newest first, one person's, and one order's (or product's) history
            builder.HasIndex(x => x.At);
            builder.HasIndex(x => new { x.UserId, x.At });
            builder.HasIndex(x => new { x.Area, x.TargetId });
        }
    }
}
