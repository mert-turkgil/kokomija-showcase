using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kokomija.Data.Configurations
{
    public class PromotionConfiguration : IEntityTypeConfiguration<Promotion>
    {
        public void Configure(EntityTypeBuilder<Promotion> builder)
        {
            builder.HasKey(x => x.Id);
            // The shop reads the promotions that haven't ended; the Omnibus price reads the ones of the last weeks
            builder.HasIndex(x => x.EndsAt);
            // A category that goes leaves its promotion covering nothing; the record stays
            builder.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.SetNull);
            builder.HasMany(x => x.Products).WithOne(p => p.Promotion).HasForeignKey(p => p.PromotionId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class PromotionProductConfiguration : IEntityTypeConfiguration<PromotionProduct>
    {
        public void Configure(EntityTypeBuilder<PromotionProduct> builder)
        {
            builder.HasKey(x => new { x.PromotionId, x.ProductId });
            builder.HasIndex(x => x.ProductId);
            builder.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
        }
    }
}
