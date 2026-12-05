using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kokomija.Data.Configurations
{
    public class StockChangeConfiguration : IEntityTypeConfiguration<StockChange>
    {
        public void Configure(EntityTypeBuilder<StockChange> builder)
        {
            builder.HasKey(x => x.Id);
            // A product's history, newest first
            builder.HasIndex(x => new { x.ProductId, x.ChangedAt });
            builder.HasOne(x => x.ProductVariant).WithMany().HasForeignKey(x => x.ProductVariantId).OnDelete(DeleteBehavior.Cascade);
        }
    }
}
