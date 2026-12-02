using Foundry.Modules.Improvement.Domain.Schedule;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Foundry.Modules.Improvement.Infrastructure.Configurations;

internal sealed class RetrospectiveScheduleConfiguration : IEntityTypeConfiguration<RetrospectiveSchedule>
{
    public void Configure(EntityTypeBuilder<RetrospectiveSchedule> builder)
    {
        builder.ToTable("retrospective_schedule");

        builder.HasKey(s => s.Id);

        builder.Property(s => s.Id)
            .ValueGeneratedNever()
            .HasColumnName("id");

        builder.Ignore(s => s.QuietWaitExpired);

        builder.Property(s => s.DueSince)
            .HasConversion(ImprovementValueConverters.Timestamp)
            .HasColumnType("TEXT")
            .HasColumnName("due_since");

        // Stored as ticks so the accumulated wait round-trips exactly.
        builder.Property(s => s.DueRunningTime)
            .HasConversion(value => value.Ticks, ticks => TimeSpan.FromTicks(ticks))
            .HasDefaultValue(TimeSpan.Zero)
            .HasColumnName("due_running_time_ticks");
    }
}
