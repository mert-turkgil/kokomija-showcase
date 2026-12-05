using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kokomija.Data.Configurations
{
    public class AppErrorConfiguration : IEntityTypeConfiguration<AppError>
    {
        public void Configure(EntityTypeBuilder<AppError> builder)
        {
            builder.HasKey(x => x.Id);
            // One row per kind of error; the newest first
            builder.HasIndex(x => x.Fingerprint).IsUnique();
            builder.HasIndex(x => x.LastSeen);
        }
    }
}
