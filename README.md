# Order Management API

REST API manajemen order berbasis ASP.NET Core (.NET 10), Entity Framework Core, dan SQLite. Fokus utamanya adalah menjaga konsistensi data stok, status order, dan idempotency saat banyak request masuk bersamaan.

## Cara Menjalankan

Prasyarat: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Tidak perlu install database terpisah karena SQLite otomatis dibuat dan di-migrate saat aplikasi pertama kali jalan.

```powershell
# Jalankan test (15 test: 12 fungsional + 3 concurrency)
dotnet test

# Jalankan API
dotnet run --project OrderManagement.Api --urls http://localhost:5180
```

Swagger UI tersedia di `http://localhost:5180/swagger` saat environment `Development`.

### Seed Data Awal

Saat startup, migration otomatis mengisi 3 produk contoh di tabel `Products`:

| ID | Nama | Stok Awal | Harga |
|---:|------|----------:|------:|
| 1 | Kabel HDMI 2m | 15 | 75.000 |
| 2 | Mouse Wireless | 50 | 150.000 |
| 3 | Keyboard Mechanical | 0 | 450.000 |

## Daftar Endpoint

| Method | Path | Keterangan |
|--------|------|------------|
| `GET` | `/products` | Daftar produk beserta sisa stok |
| `GET` | `/products/{id}` | Detail satu produk |
| `POST` | `/orders` | Buat order baru (mendukung header `Idempotency-Key`; `201` untuk order baru, `200` untuk replay) |
| `GET` | `/orders` | List order dengan filter `status`, `customerId`, `from`, `to`, serta `page` & `pageSize` (default `20`, maks `100`) |
| `GET` | `/orders/{id}` | Detail order |
| `PATCH` | `/orders/{id}/status` | Update status (`Pending -> Confirmed -> Shipped -> Delivered`, atau `Cancelled` dari `Pending`/`Confirmed`) |
| `POST` | `/orders/{id}/cancel` | Cancel order dan kembalikan stok |

Semua error (validasi, bisnis error, concurrency conflict, maupun unhandled error) dikembalikan dengan format seragam:

```json
{
  "error": {
    "code": "INSUFFICIENT_STOCK",
    "message": "Insufficient stock for product 1. Requested 10, available 5.",
    "traceId": "..."
  }
}
```

Header `X-Correlation-Id` diterima dari client (atau dibuat otomatis jika tidak dikirim), diteruskan ke scope `ILogger`, dikembalikan di response header, dan dicantumkan sebagai `traceId` di body error.

---

## Penanganan Race Condition & Concurrency

Logika concurrency ada di `OrderManagement.Api/Services/OrderService.cs` dan `OrderManagement.Api/Data/SqlitePragmasInterceptor.cs`.

### 1. Skenario A — Pemotongan Stok Bersamaan (Atomic SQL Update)

**Masalah:** Pola klasik *read-then-write* (`SELECT StockQuantity`, cek di C#, lalu `UPDATE`) punya celah TOCTOU (*time-of-check to time-of-use*). Dua request yang baca stok `15` secara bersamaan sama-sama merasa stok cukup untuk pesan `10`, lalu keduanya mengurangi stok hingga hasilnya minus atau over-sold.

**Solusi:** Pemotongan stok dilakukan dalam satu statement SQL atomik:

```sql
UPDATE Products
SET StockQuantity = StockQuantity - @qty
WHERE Id = @productId AND StockQuantity >= @qty
```

Database menjamin pengecekan `StockQuantity >= @qty` dan pengurangan stok berjalan sebagai satu operasi. Jika `rows affected == 0`, stok memang tidak cukup, transaksi di-rollback, dan API mengembalikan `422 Unprocessable Entity` (`INSUFFICIENT_STOCK`).

### 2. Skenario B — Bentrokan Update Status (Optimistic Concurrency)

**Masalah:** Dua admin membuka order yang sama (status `Confirmed`), lalu hampir bersamaan mengubah statusnya ke arah berbeda (`Shipped` vs `Cancelled`). Tanpa proteksi, request kedua akan menimpa perubahan pertama secara diam-diam (*lost update*).

**Solusi:** Menggunakan optimistic locking lewat kolom `Order.Version` dengan atribut `[ConcurrencyCheck]`:
1. Client bisa mengirim `version` terakhir yang dibaca (atau EF Core otomatis memakai nilai `Version` yang di-load di awal request).
2. Saat `SaveChangesAsync`, EF Core menghasilkan query `UPDATE Orders SET ..., Version = @newVersion WHERE Id = @id AND Version = @originalVersion`.
3. Request pertama berhasil dan menaikkan `Version`. Request kedua mendapat `0` baris ter-update, memicu `DbUpdateConcurrencyException`, lalu diubah menjadi `409 Conflict` (`CONCURRENCY_CONFLICT`) agar admin melakukan reload.

**Kenapa `int Version` manual, bukan `RowVersion` (`byte[]` / `[Timestamp]`)?**
`RowVersion` auto-increment adalah fitur spesifik SQL Server. SQLite tidak menyediakan tipe kolom seperti itu sehingga `INSERT` akan gagal (`NOT NULL constraint failed`). Menaikkan `Version` secara eksplisit di service memberikan mekanisme optimistic concurrency yang sama dan tetap portabel ke database lain.

**Kenapa optimistic locking, bukan pessimistic locking (`SELECT ... FOR UPDATE`)?**
Konflik update status pada satu order relatif jarang terjadi dan prosesnya singkat. Pessimistic locking menahan row lock lebih lama dan kurang cocok dengan SQLite. Optimistic locking menjaga throughput pembacaan tetap ringan dan memberi feedback `409` yang jelas ketika konflik benar-benar terjadi.

### 3. Skenario C — Justifikasi & Mekanisme Idempotency (`POST /orders`)

**Masalah:** Jaringan putus-nyambung atau user menekan tombol submit dua kali bisa mengirim `POST /orders` dengan `Idempotency-Key` yang sama, bahkan secara paralel dalam hitungan milidetik.

**Kenapa pendekatan "cek dulu baru insert" tidak cukup?**
Jika dua request identik masuk bersamaan dan sama-sama mengecek `SELECT * FROM IdempotencyRecords WHERE Key = @key`, keduanya bisa sama-sama mendapat hasil kosong, lalu keduanya lanjut membuat order baru (double order).

**Solusi — Claim-First Pattern dengan Primary Key Database:**
1. Tabel `IdempotencyRecords` menjadikan `Key` sebagai **Primary Key** (`[Key]`).
2. Begitu transaksi `CreateOrderAsync` dimulai, API langsung melakukan `INSERT` baris klaim (`Status = "Processing"`) dan `SaveChangesAsync`.
3. Jika dua request paralel membawa key yang sama, database sendiri yang menentukan pemenangnya:
   - **Request pertama** berhasil insert, lalu lanjut memotong stok dan membuat order.
   - **Request kedua** tertahan lock SQLite sebentar, lalu gagal dengan `UNIQUE constraint violation` (SQLite error code `19`). Transaksinya di-rollback, lalu masuk ke `WaitForReplayAsync` untuk membaca `ResponsePayload` milik pemenang.
4. **Satu transaksi untuk semua:** Klaim key (`Processing`), pembuatan order, dan pengisian hasil akhir (`Status = "Completed"` + `ResponsePayload`) di-commit dalam **satu transaksi DB yang sama**. Jadi tidak ada jendela di mana order sudah tersimpan tapi record idempotency belum tercatat jika proses tiba-tiba crash.
5. **Status HTTP `200 OK` vs `201 Created`:** Request pertama mengembalikan `201 Created`, sedangkan hasil replay mengembalikan `200 OK` dengan body `OrderResponse` yang identik supaya client bisa membedakan mana pembuatan order baru dan mana hasil replay.

### 4. Race Condition Tambahan yang Ikut Ditangani

Selain tiga skenario utama di atas, ada tiga celah race condition tambahan yang diantisipasi:

1. **Double-cancel pada order yang sama (`CancelOrderAsync`):** Jika dua request `POST /orders/{id}/cancel` masuk bersamaan, tanpa proteksi keduanya bisa mengembalikan stok dua kali lipat. Dengan membungkus pengembalian stok dan increment `Order.Version` dalam satu transaksi, request kedua akan membentur `DbUpdateConcurrencyException` (`409 Conflict`), transaksinya di-rollback, dan pengembalian stok ganda otomatis batal.
2. **Produk yang sama ditulis lebih dari sekali dalam satu request:** Sebelum memotong stok, item dengan `ProductId` yang sama digabung (`GroupBy`) dan quantity-nya dijumlahkan. Ini mencegah pemotongan stok parsial yang membingungkan serta menghindari baris `OrderItem` duplikat.
3. **Crash di antara commit order dan penyimpanan idempotency:** Diselesaikan dengan menyimpan `Order` dan mengupdate `IdempotencyRecord` menjadi `Completed` dalam satu transaksi DB (dijelaskan di Skenario C).

---

## Keputusan Desain & Trade-off

- **SQLite + WAL mode (`SqlitePragmasInterceptor`):** Dipilih agar reviewer bisa langsung menjalankan `dotnet run` dan `dotnet test` tanpa setup SQL Server/PostgreSQL. Secara default SQLite memakai `journal_mode=DELETE` dan `busy_timeout=0` yang langsung melempar `database is locked` saat ada writer bersamaan. Interceptor mengaktifkan `PRAGMA journal_mode=WAL; PRAGMA busy_timeout=10000; PRAGMA foreign_keys=ON;` di setiap koneksi agar writer yang bentrok mau mengantre hingga 10 detik.
  - *Trade-off:* SQLite hanya mengizinkan satu writer aktif dalam satu waktu. Untuk beban produksi dengan trafik tulis tinggi, tinggal ganti provider EF Core dan connection string ke PostgreSQL atau SQL Server tanpa mengubah query/domain logic.
- **Test integrasi real HTTP & DB (`WebApplicationFactory<Program>`):** Test di `OrderManagement.Api.Tests` tidak memakai mock repository atau `InMemoryDatabase`, melainkan menjalankan pipeline HTTP penuh terhadap file SQLite sementara agar perilaku transaksi, constraint, dan concurrency (`Task.WhenAll`) benar-benar teruji.
