using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kokomija.Data.Configurations
{
    public class DeveloperRequestConfiguration : IEntityTypeConfiguration<DeveloperRequest>
    {
        public void Configure(EntityTypeBuilder<DeveloperRequest> builder)
        {
            builder.ToTable("DeveloperRequests");
            builder.HasKey(r => r.Id);

            builder.Property(r => r.Topic).IsRequired().HasMaxLength(40);
            builder.Property(r => r.Details).IsRequired().HasMaxLength(2000);
            builder.Property(r => r.RequestedById).HasMaxLength(450);
            builder.Property(r => r.RequestedBy).IsRequired().HasMaxLength(256);

            // The waiting ones first, newest first
            builder.HasIndex(r => new { r.DoneAt, r.CreatedAt });
        }
    }
}
