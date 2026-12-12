using Microsoft.EntityFrameworkCore;
using OrderManagement.Api.Models;

namespace OrderManagement.Api.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Product>().Property(p => p.Price).HasColumnType("decimal(18,2)");

        modelBuilder.Entity<OrderItem>().Property(i => i.UnitPrice).HasColumnType("decimal(18,2)");

        // Data awal produk biar API langsung bisa dicoba tanpa isi DB manual.
        // Produk 1 (stok 15) dipakai buat simulasi Skenario A.
        modelBuilder.Entity<Product>().HasData(
            new Product { Id = 1, Name = "Kabel HDMI 2m", StockQuantity = 15, Price = 75000m },
            new Product { Id = 2, Name = "Mouse Wireless", StockQuantity = 50, Price = 150000m },
            new Product { Id = 3, Name = "Keyboard Mechanical", StockQuantity = 0, Price = 450000m }
        );
    }
}