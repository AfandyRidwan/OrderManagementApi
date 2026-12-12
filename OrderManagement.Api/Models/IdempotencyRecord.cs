using System.ComponentModel.DataAnnotations;

namespace OrderManagement.Api.Models;

// Satu baris mewakili satu Idempotency-Key. Karena Key jadi primary key,
// database otomatis nolak INSERT kedua dengan key yang sama (UNIQUE constraint).
// Jadi request pertama yang berhasil insert dianggap pemiliknya, sedangkan
// request kembaran yang kalah tinggal balikin response tersimpan tanpa bikin order dobel.
public class IdempotencyRecord{
    [Key]
    public string Key { get; set; } = string.Empty;
    public int? OrderId { get; set; }
    public Order? Order { get; set; }

    // Status proses: "Processing" atau "Completed"
    public string Status { get; set; } = "Processing";

    // JSON dari OrderResponse yang pernah dikembalikan untuk key ini
    public string? ResponsePayload { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

