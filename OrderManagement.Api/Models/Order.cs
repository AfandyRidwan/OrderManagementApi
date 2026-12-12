using System.ComponentModel.DataAnnotations;
namespace OrderManagement.Api.Models
{
    public class Order
    {
        public int Id { get; set; }
        public string CustomerId { get; set; } = string.Empty;
        public string ShippingAddress { get; set; } = string.Empty;
        public OrderStatus Status { get; set; } = OrderStatus.Pending;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        // Token buat optimistic concurrency. EF Core otomatis masukin nilai awal
        // Version ke klausa WHERE tiap kali UPDATE — kalau barisnya sudah keburu diubah
        // request lain, UPDATE kena 0 baris dan EF Core lempar DbUpdateConcurrencyException.
        // Nilainya kita naikkan manual di kode karena SQLite belum punya tipe rowversion
        // otomatis seperti SQL Server.
        [ConcurrencyCheck]
        public int Version { get; set; }
        public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();
    }
}