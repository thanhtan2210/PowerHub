using Microsoft.EntityFrameworkCore;

namespace PowerHub.Telemetry.Data;

public sealed class TelemetryDb(DbContextOptions<TelemetryDb> options) : DbContext(options)
{
    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();

    public DbSet<DeviceReference> Devices => Set<DeviceReference>();

    public DbSet<DeviceAccess> Access => Set<DeviceAccess>();

    public DbSet<Reading> Readings => Set<Reading>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InboxMessage>(inbox =>
        {
            inbox.ToTable("inbox_messages");
            inbox.HasKey(i => i.EventId);
            inbox.Property(i => i.EventId).ValueGeneratedNever();
            inbox.Property(i => i.EventType).HasMaxLength(100);
        });

        modelBuilder.Entity<DeviceReference>(device =>
        {
            device.ToTable("device_references");
            device.Property(d => d.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<DeviceAccess>(access =>
        {
            access.ToTable("device_access");
            access.HasKey(a => new { a.DeviceId, a.UserId });
            access.HasOne<DeviceReference>().WithMany().HasForeignKey(a => a.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Reading>(reading =>
        {
            reading.ToTable("readings");
            reading.HasKey(r => new { r.DeviceId, r.MessageId });
            reading.HasIndex(r => new { r.DeviceId, r.ObservedAt });
            reading.Property(r => r.Data).HasColumnType("jsonb");
            reading.Property(r => r.Provenance).HasColumnType("jsonb");
        });
    }
}
