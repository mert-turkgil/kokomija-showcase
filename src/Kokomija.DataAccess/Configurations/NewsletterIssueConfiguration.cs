using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kokomija.Data.Configurations
{
    public class NewsletterIssueConfiguration : IEntityTypeConfiguration<NewsletterIssue>
    {
        public void Configure(EntityTypeBuilder<NewsletterIssue> builder)
        {
            builder.ToTable("NewsletterIssues");
            builder.HasKey(i => i.Id);

            builder.Property(i => i.Kind).IsRequired().HasConversion<string>().HasMaxLength(20);
            builder.Property(i => i.Topic).IsRequired().HasConversion<string>().HasMaxLength(20);
            builder.Property(i => i.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
            builder.Property(i => i.TitlePl).IsRequired().HasMaxLength(200);
            builder.Property(i => i.TitleEn).IsRequired().HasMaxLength(200);
            builder.Property(i => i.TextPl).IsRequired().HasMaxLength(2000);
            builder.Property(i => i.TextEn).IsRequired().HasMaxLength(2000);
            builder.Property(i => i.LinkPl).IsRequired().HasMaxLength(400);
            builder.Property(i => i.LinkEn).IsRequired().HasMaxLength(400);
            builder.Property(i => i.Image).HasMaxLength(400);
            builder.Property(i => i.CreatedBy).HasMaxLength(256);

            builder.HasIndex(i => new { i.Status, i.CreatedAt });
        }
    }
}
