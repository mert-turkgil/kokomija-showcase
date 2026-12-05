using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kokomija.Data.Configurations
{
    public class WordingOverrideConfiguration : IEntityTypeConfiguration<WordingOverride>
    {
        public void Configure(EntityTypeBuilder<WordingOverride> builder)
        {
            builder.HasKey(x => x.Id);
            // One changed text per key and language
            builder.HasIndex(x => new { x.ResourceFile, x.Key, x.Culture }).IsUnique();
        }
    }
}
