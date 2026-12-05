using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kokomija.Data.Configurations
{
    public class ProductDraftConfiguration : IEntityTypeConfiguration<ProductDraft>
    {
        public void Configure(EntityTypeBuilder<ProductDraft> builder)
        {
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Title).HasMaxLength(200);
            builder.Property(x => x.DataJson).IsRequired();
            builder.Property(x => x.CreatedById).HasMaxLength(450);
            builder.Property(x => x.CreatedByName).HasMaxLength(256);
            builder.HasIndex(x => x.UpdatedAt);
        }
    }
}
