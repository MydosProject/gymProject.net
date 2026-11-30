using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NO23.Web.Domain.Entities;

namespace NO23.Web.Data.Configurations;

public class ExpenseConfiguration : IEntityTypeConfiguration<Expense>
{
    public void Configure(EntityTypeBuilder<Expense> builder)
    {
        builder.Property(item => item.Amount).HasPrecision(10, 2);
        builder.Property(item => item.Description).HasMaxLength(300);
        builder.Property(item => item.CreatedByUserId).HasMaxLength(450);
        builder.HasIndex(item => item.Date);
    }
}
