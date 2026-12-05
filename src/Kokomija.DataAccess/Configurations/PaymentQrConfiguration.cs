using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kokomija.Data.Configurations
{
    public class PaymentQrConfiguration : IEntityTypeConfiguration<PaymentQr>
    {
        public void Configure(EntityTypeBuilder<PaymentQr> builder)
        {
            builder.HasKey(x => x.Id);
            builder.HasIndex(x => x.Token).IsUnique();
            builder.HasIndex(x => x.Status);
            builder.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.SetNull);
            builder.HasMany(x => x.Lines).WithOne(l => l.PaymentQr).HasForeignKey(l => l.PaymentQrId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public class QrLinkConfiguration : IEntityTypeConfiguration<QrLink>
    {
        public void Configure(EntityTypeBuilder<QrLink> builder)
        {
            builder.HasKey(x => x.Id);
            builder.HasIndex(x => x.Code).IsUnique();
            // A printed code outlives its target: it then opens the shop
            builder.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.SetNull);
            builder.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.SetNull);
            builder.HasOne(x => x.Coupon).WithMany().HasForeignKey(x => x.CouponId).OnDelete(DeleteBehavior.SetNull);
        }
    }

    public class PaymentQrLineConfiguration : IEntityTypeConfiguration<PaymentQrLine>
    {
        public void Configure(EntityTypeBuilder<PaymentQrLine> builder)
        {
            builder.HasKey(x => x.Id);
            // A sold variant stays: the line is the record of what was offered
            builder.HasOne(x => x.ProductVariant).WithMany().HasForeignKey(x => x.ProductVariantId).OnDelete(DeleteBehavior.Restrict);
        }
    }
}
