using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Fscm.Traceability.Data;

public sealed class FactoryDbContext(DbContextOptions<FactoryDbContext> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<DateTimeOffset>().HaveConversion<UtcConverter>();
        builder.Properties<DateTimeOffset?>().HaveConversion<UtcConverter>();
    }
    private sealed class UtcConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(x => x.ToUniversalTime(), x => x);
    protected override void OnModelCreating(ModelBuilder model)
    {
        var vehicle = model.Entity<FactoryVehicle>();
        vehicle.ToTable("FACTORY_VEHICLE", t => t.HasCheckConstraint("CK_FACTORY_VEHICLE_Capacity", "\"Capacity\" > 0"));
        vehicle.HasKey(x => x.Id);
        vehicle.Property(x => x.PlateNumber).HasMaxLength(30);
        vehicle.Property(x => x.PlateKey).HasMaxLength(30);
        vehicle.Property(x => x.VehicleType).HasMaxLength(50);
        vehicle.HasIndex(x => x.PlateKey).IsUnique();
        var driver = model.Entity<FactoryDriver>();
        driver.ToTable("FACTORY_DRIVER");
        driver.HasKey(x => x.Id);
        driver.Property(x => x.Code).HasMaxLength(20);
        driver.Property(x => x.FullName).HasMaxLength(100);
        driver.Property(x => x.Phone).HasMaxLength(30);
        driver.Property(x => x.LicenseNumber).HasMaxLength(80);
        driver.HasIndex(x => x.Code).IsUnique();
        driver.HasIndex(x => x.LicenseNumber).IsUnique();
        var skuMaster = model.Entity<FactorySkuMasterSnapshot>();
        skuMaster.ToTable("FACTORY_SKU_MASTER_SNAPSHOT");
        skuMaster.Property(x => x.Id).ValueGeneratedNever();
        skuMaster.Property(x => x.ProductsJson).HasColumnType("jsonb");
        var syncSchedule = model.Entity<Fscm.Traceability.Services.FactorySkuSyncSchedule>();
        syncSchedule.ToTable("FACTORY_SKU_SYNC_SCHEDULE");
        syncSchedule.Property(x => x.Id).ValueGeneratedNever();
        var syncRun = model.Entity<FactorySkuSyncRun>();
        syncRun.ToTable("FACTORY_SKU_SYNC_RUN");
        syncRun.Property(x => x.Id).ValueGeneratedNever();
        syncRun.HasIndex(x => new { x.StartedAt, x.Id });
        syncRun.HasIndex(x => x.Status).IsUnique().HasFilter("\"Status\" = 'Running'");
        syncRun.HasOne<FactorySkuSyncRun>().WithMany().HasForeignKey(x => x.RetryOfId).OnDelete(DeleteBehavior.Restrict);
        var b = model.Entity<FactoryProductionBatch>();
        b.ToTable("FACTORY_PRODUCTION_BATCH", t => {
            t.HasCheckConstraint("CK_FACTORY_BATCH_Dates", "\"ProductionDate\" < \"ExpirationDate\"");
            t.HasCheckConstraint("CK_FACTORY_BATCH_Line", "\"ProductionLine\" ~ '^[A-Z]$'");
            t.HasCheckConstraint("CK_FACTORY_BATCH_Supplement",
                "(\"SupplementalCartonCount\" = 0 AND \"SupplementReason\" IS NULL AND \"SupplementReference\" IS NULL) " +
                "OR (\"SupplementalCartonCount\" BETWEEN 1 AND 9999 AND \"ProductionScheduleId\" IS NOT NULL " +
                "AND \"SupplementReason\" IS NOT NULL AND \"SupplementReason\" IN ('replacement', 'reserve'))");
            t.HasCheckConstraint("CK_FACTORY_BATCH_Count", "\"DailySequence\" BETWEEN 1 AND 9999 AND \"UnitsPerCarton\" > 0");
        });
        b.Property(x => x.SupplementalCartonCount).HasDefaultValue(0);
        b.Property(x => x.SupplementReason).HasMaxLength(20);
        b.Property(x => x.SupplementReference).HasMaxLength(120);
        b.HasOne<FactoryProductionSchedule>().WithMany().HasForeignKey(x => x.ProductionScheduleId).OnDelete(DeleteBehavior.Restrict);
        b.HasKey(x => x.Id); b.Property(x => x.Code).HasMaxLength(80); b.Property(x => x.FactoryCode).HasMaxLength(12);
        b.Property(x => x.Sku).HasMaxLength(50); b.Property(x => x.ProductName).HasMaxLength(300);
        b.Property(x => x.ProductionLine).HasMaxLength(1); b.Property(x => x.OperationKey).HasMaxLength(100); b.Property(x => x.RequestHash).HasMaxLength(64);
        b.HasIndex(x => x.Code).IsUnique(); b.HasIndex(x => x.OperationKey).IsUnique();
        b.HasIndex(x => new { x.FactoryCode, x.ProductionDate, x.DailySequence }).IsUnique();
        var p = model.Entity<FactoryPallet>();
        p.ToTable("FACTORY_PALLET", t => t.HasCheckConstraint("CK_FACTORY_PALLET_Status", "\"Status\" IN ('Packed','Dispatched','Received')"));
        p.HasKey(x => x.Id); p.Property(x => x.Code).HasMaxLength(100); p.Property(x => x.Version).IsConcurrencyToken();
        p.Property(x => x.DispatchCode).HasMaxLength(80);
        p.HasIndex(x => x.Code).IsUnique();
        p.HasIndex(x => x.DispatchNoteId);
        p.HasOne<FactoryProductionBatch>().WithMany().HasForeignKey(x => x.ProductionBatchId).OnDelete(DeleteBehavior.Restrict);
        p.HasOne<FactoryDispatchNote>().WithMany().HasForeignKey(x => x.DispatchNoteId).OnDelete(DeleteBehavior.SetNull);
        var supplement = model.Entity<FactoryReceiptSupplement>();
        supplement.ToTable("FACTORY_RECEIPT_SUPPLEMENT");
        supplement.HasKey(x => x.ReceiptDocumentId);
        supplement.Property(x => x.ReceiptDocumentId).ValueGeneratedNever();
        supplement.Property(x => x.ReceiptCode).HasMaxLength(100);
        supplement.HasOne<FactoryPallet>().WithMany().HasForeignKey(x => x.OriginalPalletId).OnDelete(DeleteBehavior.Restrict);
        supplement.HasOne<FactoryPallet>().WithMany().HasForeignKey(x => x.ReceivedPalletId).OnDelete(DeleteBehavior.Restrict);
        var d = model.Entity<FactoryDispatchNote>();
        d.ToTable("FACTORY_DISPATCH_NOTE");
        d.HasKey(x => x.Id);
        d.HasOne<FactoryVehicle>().WithMany().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Restrict);
        d.HasOne<FactoryDriver>().WithMany().HasForeignKey(x => x.DriverId).OnDelete(DeleteBehavior.Restrict);
        d.Property(x => x.SplitFromPalletCode).HasMaxLength(100);
        d.Property(x => x.SplitRequestHash).HasMaxLength(64);
        d.Property(x => x.Code).HasMaxLength(80);
        d.Property(x => x.RequestHash).HasMaxLength(64);
        d.HasIndex(x => x.Code).IsUnique();
        d.HasIndex(x => x.OriginalReceiptId);
        d.HasIndex(x => x.OriginalPalletId);
        d.HasOne<FactoryDispatchNote>().WithMany().HasForeignKey(x => x.OriginalDispatchId).OnDelete(DeleteBehavior.Restrict);
        d.Property(x => x.FactoryCode).HasMaxLength(12);
        d.Property(x => x.DestinationWarehouseName).HasMaxLength(200);
        d.Property(x => x.VehicleNumber).HasMaxLength(50);
        d.Property(x => x.DriverName).HasMaxLength(100);
        d.Property(x => x.CreatedByName).HasMaxLength(150);
        var c = model.Entity<FactoryCarton>();
        c.ToTable("FACTORY_CARTON"); c.HasKey(x => x.Id); c.Property(x => x.Code).HasMaxLength(120); c.HasIndex(x => x.Code).IsUnique();
        c.Property(x => x.IsSupplemental).HasDefaultValue(false);
        c.HasOne<FactoryPallet>().WithMany().HasForeignKey(x => x.PalletId).OnDelete(DeleteBehavior.Restrict);
        var u = model.Entity<FactoryProductUnit>();
        u.ToTable("FACTORY_PRODUCT_UNIT"); u.HasKey(x => x.Id); u.Property(x => x.Code).HasMaxLength(160); u.HasIndex(x => x.Code).IsUnique();
        u.HasOne<FactoryCarton>().WithMany().HasForeignKey(x => x.CartonId).OnDelete(DeleteBehavior.Restrict);
        var spec = model.Entity<FactorySkuPackagingSpec>();
        spec.ToTable("FACTORY_SKU_PACKAGING_SPEC", t => {
            t.HasCheckConstraint("CK_FACTORY_PACKAGING_Units", "\"UnitsPerCarton\" BETWEEN 1 AND 1000");
            t.HasCheckConstraint("CK_FACTORY_PACKAGING_Cartons", "\"CartonsPerPallet\" BETWEEN 1 AND 100");
        });
        spec.HasKey(x => x.ProductId);
        spec.Property(x => x.Sku).HasMaxLength(50);
        spec.Property(x => x.ProductName).HasMaxLength(300);
        var schedule = model.Entity<FactoryProductionSchedule>();
        schedule.ToTable("FACTORY_PRODUCTION_SCHEDULE", t => {
            t.HasCheckConstraint("CK_FACTORY_SCHEDULE_Period", "\"Period\" IN ('day','week','month','year')");
            t.HasCheckConstraint("CK_FACTORY_SCHEDULE_Counts", "\"BatchCount\" BETWEEN 1 AND 9999 AND \"CartonsPerBatch\" BETWEEN 1 AND 9999");
            t.HasCheckConstraint("CK_FACTORY_SCHEDULE_CartonCount", "\"CartonCount\" > 0");
        });
        schedule.HasKey(x => x.Id);
        schedule.Property(x => x.Version).IsConcurrencyToken();
        schedule.Property(x => x.Status).HasMaxLength(20);
        schedule.Property(x => x.DistributionsJson).HasColumnType("jsonb");
        schedule.Property(x => x.ReleasedDistributionsJson).HasColumnType("jsonb");
        schedule.HasIndex(x => new { x.Period, x.StartDate, x.ProductId }).IsUnique();
        schedule.Property(x => x.Period).HasMaxLength(5);
        schedule.Property(x => x.Sku).HasMaxLength(50);
        schedule.Property(x => x.ProductName).HasMaxLength(300);
        var line = model.Entity<FactoryProductionLine>();
        line.ToTable("FACTORY_PRODUCTION_LINE", t =>
            t.HasCheckConstraint("CK_FACTORY_PRODUCTION_LINE_Code", "\"Code\" ~ '^[A-Z]$'"));
        line.HasKey(x => x.Code);
        line.Property(x => x.Code).HasMaxLength(1);
        line.Property(x => x.Name).HasMaxLength(80);
        line.HasData(new[] { "A", "B", "C", "D" }.Select(code =>
            new FactoryProductionLine { Code = code, Name = "Line " + code }).ToArray());
        var rule = model.Entity<FactoryLineSkuRule>();
        rule.ToTable("FACTORY_LINE_SKU_RULE", t =>
            t.HasCheckConstraint("CK_FACTORY_LINE_SKU_Line", "\"ProductionLine\" ~ '^[A-Z]$'"));
        rule.HasKey(x => x.Id);
        rule.Property(x => x.ProductionLine).HasMaxLength(1);
        rule.Property(x => x.Sku).HasMaxLength(50);
        rule.Property(x => x.ProductName).HasMaxLength(300);
        rule.HasIndex(x => new { x.ProductionLine, x.ProductId }).IsUnique();
    }
}
