using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Larkfield.Web.Data;

public static class Warehouses
{
    public const string Leeds = "Leeds";
    public const string Glasgow = "Glasgow";
    public static readonly string[] All = [Glasgow, Leeds];
}

public class Item { [Key] public string ItemNo { get; set; } = ""; public string Name { get; set; } = ""; }

public class SalesLine
{
    public int Id { get; set; }
    public string OrderNo { get; set; } = "";
    public string Customer { get; set; } = "";
    public string ItemNo { get; set; } = "";
    public string Warehouse { get; set; } = "";
    public int Quantity { get; set; }
    public DateOnly DueDate { get; set; }
    public bool Shipped { get; set; }
}

public class Stock
{
    public string ItemNo { get; set; } = "";
    public string Warehouse { get; set; } = "";
    public int OnHand { get; set; }
    public DateTimeOffset AsOf { get; set; }
}

public class PurchaseLine
{
    public int Id { get; set; }
    public string PoNo { get; set; } = "";
    public string Supplier { get; set; } = "";
    public string ItemNo { get; set; } = "";
    public string Warehouse { get; set; } = "";
    public int Quantity { get; set; }
    /// <summary>Null when the supplier hasn't given a date.</summary>
    public DateOnly? ExpectedDate { get; set; }
}

public enum TransferStatus { Proposed, Approved, Rejected, Confirmed, CountDiffers }

public class Transfer
{
    public Guid Id { get; set; }
    public string ItemNo { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public int Quantity { get; set; }
    public TransferStatus Status { get; set; }
    public string RequestedBy { get; set; } = "";
    public DateTime RequestedAt { get; set; }
    public string? DecidedBy { get; set; }
}

public class OutboxMessage
{
    public Guid Id { get; set; }
    public string Type { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

public class StockCheckTask
{
    public Guid Id { get; set; }
    public string Warehouse { get; set; } = "";
    public string ItemNo { get; set; } = "";
    public int Quantity { get; set; }
    public int? Counted { get; set; }
    public string? CompletedBy { get; set; }
}

public class AuditEntry
{
    public int Id { get; set; }
    public DateTime At { get; set; }
    public string User { get; set; } = "";
    public string Action { get; set; } = "";
    public Guid TransferId { get; set; }
}

public enum IncidentStatus { Open, Closed }

public class QualityIncident
{
    public Guid Id { get; set; }
    public string ItemNo { get; set; } = "";
    public string Warehouse { get; set; } = "";
    public int Quantity { get; set; }
    public string Reason { get; set; } = "";
    /// <summary>Exactly what the worker submitted.</summary>
    public string Description { get; set; } = "";
    /// <summary>File paths inside the photos folder.</summary>
    public List<string> Photos { get; set; } = [];
    public IncidentStatus Status { get; set; }
    public string ReportedBy { get; set; } = "";
    public DateTime ReportedAt { get; set; }
    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedAt { get; set; }
}

public class OpsDb(DbContextOptions<OpsDb> options) : DbContext(options)
{
    public DbSet<Item> Items => Set<Item>();
    public DbSet<SalesLine> SalesLines => Set<SalesLine>();
    public DbSet<Stock> Stock => Set<Stock>();
    public DbSet<PurchaseLine> PurchaseLines => Set<PurchaseLine>();
    public DbSet<Transfer> Transfers => Set<Transfer>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<StockCheckTask> Tasks => Set<StockCheckTask>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<QualityIncident> QualityIncidents => Set<QualityIncident>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Stock>().HasKey(s => new { s.ItemNo, s.Warehouse });
        model.Entity<Transfer>().Property(t => t.Status).HasConversion<string>().IsConcurrencyToken();
        model.Entity<StockCheckTask>().Property(t => t.Id).ValueGeneratedNever();
        model.Entity<StockCheckTask>().Property(t => t.Counted).IsConcurrencyToken();
        model.Entity<OutboxMessage>().Property(m => m.Id).ValueGeneratedNever();
        model.Entity<QualityIncident>().Property(i => i.Id).ValueGeneratedNever();
        model.Entity<QualityIncident>().Property(i => i.Status).HasConversion<string>().IsConcurrencyToken();
    }
}
