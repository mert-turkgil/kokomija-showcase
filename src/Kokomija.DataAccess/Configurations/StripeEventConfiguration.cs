using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kokomija.Data.Configurations
{
    public class StripeEventConfiguration : IEntityTypeConfiguration<StripeEvent>
    {
        public void Configure(EntityTypeBuilder<StripeEvent> builder)
        {
            builder.ToTable("StripeEvents");
            builder.HasKey(e => e.EventId);

            builder.Property(e => e.EventId).HasMaxLength(255);
            builder.Property(e => e.Type).IsRequired().HasMaxLength(100);
            builder.Property(e => e.ObjectId).HasMaxLength(255);
            builder.Property(e => e.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
            builder.Property(e => e.LastError).HasMaxLength(2000);
            builder.Property(e => e.PayloadHash).IsRequired().HasMaxLength(64);

            // The Root screen lists newest first, by status
            builder.HasIndex(e => e.ReceivedAt);
            builder.HasIndex(e => new { e.Status, e.ReceivedAt });
            builder.HasIndex(e => e.ObjectId);
        }
    }

    public class EmailLogConfiguration : IEntityTypeConfiguration<EmailLog>
    {
        public void Configure(EntityTypeBuilder<EmailLog> builder)
        {
            builder.ToTable("EmailLogs");
            builder.HasKey(e => e.Id);

            builder.Property(e => e.Kind).HasMaxLength(60);
            builder.Property(e => e.Recipient).IsRequired().HasMaxLength(320);
            builder.Property(e => e.Subject).IsRequired().HasMaxLength(300);
            builder.Property(e => e.ReplyTo).HasMaxLength(320);
            builder.Property(e => e.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
            builder.Property(e => e.Error).HasMaxLength(1000);

            builder.HasIndex(e => e.CreatedAt);
            builder.HasIndex(e => new { e.Status, e.CreatedAt });
        }
    }
}
