using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OrderManagement.Api.Data;
using OrderManagement.Api.Dtos;
using OrderManagement.Api.Models;

namespace OrderManagement.Api.Services;

public interface IOrderService
{
    Task<(OrderResponse Response, bool IsReplay)> CreateOrderAsync(
        CreateOrderRequest request, string? idempotencyKey, CancellationToken ct = default);
    Task<OrderResponse> GetOrderAsync(int id, CancellationToken ct = default);
    Task<PagedResult<OrderResponse>> ListOrdersAsync(ListOrdersQuery query, CancellationToken ct = default);
    Task<OrderResponse> UpdateStatusAsync(int id, UpdateStatusRequest request, CancellationToken ct = default);
    Task<OrderResponse> CancelOrderAsync(int id, CancellationToken ct = default);
}

public class OrderService : IOrderService
{
    // Daftar transisi status yang diizinkan biar alurnya nggak lompat sembarangan
    private static readonly Dictionary<OrderStatus, OrderStatus[]> AllowedTransitions = new()
    {
        [OrderStatus.Pending] = new[] { OrderStatus.Confirmed, OrderStatus.Cancelled },
        [OrderStatus.Confirmed] = new[] { OrderStatus.Shipped, OrderStatus.Cancelled },
        [OrderStatus.Shipped] = new[] { OrderStatus.Delivered },
        [OrderStatus.Delivered] = Array.Empty<OrderStatus>(),
        [OrderStatus.Cancelled] = Array.Empty<OrderStatus>(),
    };

    private readonly AppDbContext _db;
    private readonly ILogger<OrderService> _logger;

    public OrderService(AppDbContext db, ILogger<OrderService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<(OrderResponse Response, bool IsReplay)> CreateOrderAsync(
        CreateOrderRequest request, string? idempotencyKey, CancellationToken ct = default)
    {
        // Gabungin dulu kalau ada ProductId yang ditulis lebih dari sekali di satu request.
        // Biar potong stoknya cukup sekali per produk dan nggak bikin baris OrderItem kembar.
        var lines = request.Items
            .GroupBy(i => i.ProductId)
            .Select(g => (ProductId: g.Key, Quantity: g.Sum(i => i.Quantity)))
            .ToList();

        // Pastikan semua produk yang dipesan memang ada sebelum mulai utak-atik stok.
        var productIds = lines.Select(l => l.ProductId).ToList();
        var products = await _db.Products
            .Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, ct);
        var missing = productIds.Except(products.Keys).ToList();
        if (missing.Count > 0)
            throw ApiException.BadRequest("INVALID_PRODUCT",
                $"Product(s) not found: {string.Join(", ", missing)}.");

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            if (!string.IsNullOrWhiteSpace(idempotencyKey))
            {
                // Skenario C: klaim key dulu di awal transaksi, jangan dicek manual baru insert.
                // Kalau ada request kembar masuk barengan, yang kedua bakal ketahan lock SQLite
                // lalu kena error UNIQUE constraint dan langsung diarahkan ke jalur replay.
                _db.IdempotencyRecords.Add(new IdempotencyRecord
                {
                    Key = idempotencyKey,
                    Status = "Processing"
                });
                try
                {
                    await _db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
                {
                    await tx.RollbackAsync(ct);
                    return (await WaitForReplayAsync(idempotencyKey, ct), true);
                }
            }

            // Skenario A: cek dan kurangi stok dalam satu query SQL (atomik).
            // Sengaja nggak pakai pola baca dulu baru update, soalnya di antara SELECT dan UPDATE
            // bisa ada request lain yang nyelip dan bikin stok jadi minus.
            foreach (var line in lines)
            {
                var affected = await _db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE Products SET StockQuantity = StockQuantity - {line.Quantity} WHERE Id = {line.ProductId} AND StockQuantity >= {line.Quantity}", ct);
                if (affected == 0)
                {
                    var currentStock = await _db.Products
                        .Where(p => p.Id == line.ProductId)
                        .Select(p => p.StockQuantity)
                        .SingleAsync(ct);
                    throw ApiException.Unprocessable("INSUFFICIENT_STOCK",
                        $"Insufficient stock for product {line.ProductId}. " +
                        $"Requested {line.Quantity}, available {currentStock}.");
                }
            }

            var order = new Order
            {
                CustomerId = request.CustomerId,
                ShippingAddress = request.ShippingAddress,
                Status = OrderStatus.Pending,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                Items = lines.Select(l => new OrderItem
                {
                    ProductId = l.ProductId,
                    Quantity = l.Quantity,
                    // Harga produk dikunci saat order dibuat biar kalau harga master berubah nanti, order lama nggak ikut berubah
                    UnitPrice = products[l.ProductId].Price
                }).ToList()
            };
            _db.Orders.Add(order);
            await _db.SaveChangesAsync(ct);

            var response = await LoadOrderResponseAsync(order.Id, ct);

            if (!string.IsNullOrWhiteSpace(idempotencyKey))
            {
                // Simpan hasil akhirnya di transaksi yang sama dengan order.
                // Jadi nggak ada celah order sudah commit tapi record idempotency belum kesimpan kalau aplikasi tiba-tiba crash.
                var claim = await _db.IdempotencyRecords
                    .SingleAsync(r => r.Key == idempotencyKey, ct);
                claim.OrderId = order.Id;
                claim.Status = "Completed";
                claim.ResponsePayload = JsonSerializer.Serialize(response);
                await _db.SaveChangesAsync(ct);
            }

            await tx.CommitAsync(ct);
            _logger.LogInformation(
                "Order {OrderId} created for customer {CustomerId} (idempotency key: {Key})",
                order.Id, order.CustomerId, idempotencyKey ?? "-");
            return (response, false);
        }
        catch
        {
            try { await tx.RollbackAsync(ct); } catch { /* transaksi sudah ke-rollback duluan */ }
            throw;
        }
    }

    public async Task<OrderResponse> GetOrderAsync(int id, CancellationToken ct = default)
        => OrderResponse.FromOrder(await LoadOrderAsync(id, ct));

    public async Task<PagedResult<OrderResponse>> ListOrdersAsync(
        ListOrdersQuery query, CancellationToken ct = default)
    {
        var q = _db.Orders
            .Include(o => o.Items).ThenInclude(i => i.Product)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            if (!Enum.TryParse<OrderStatus>(query.Status, ignoreCase: true, out var status))
                throw ApiException.BadRequest("INVALID_STATUS", $"Unknown status '{query.Status}'.");
            q = q.Where(o => o.Status == status);
        }
        if (!string.IsNullOrWhiteSpace(query.CustomerId))
            q = q.Where(o => o.CustomerId == query.CustomerId);
        if (query.From.HasValue)
            q = q.Where(o => o.CreatedAt >= query.From.Value);
        if (query.To.HasValue)
            q = q.Where(o => o.CreatedAt <= query.To.Value);

        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(o => o.CreatedAt)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(ct);

        return new PagedResult<OrderResponse>
        {
            Items = items.Select(OrderResponse.FromOrder).ToList(),
            Page = query.Page,
            PageSize = query.PageSize,
            TotalCount = total,
            TotalPages = (int)Math.Ceiling(total / (double)query.PageSize)
        };
    }

    public async Task<OrderResponse> UpdateStatusAsync(
        int id, UpdateStatusRequest request, CancellationToken ct = default)
    {
        if (!Enum.TryParse<OrderStatus>(request.Status, ignoreCase: true, out var newStatus))
            throw ApiException.BadRequest("INVALID_STATUS", $"Unknown status '{request.Status}'.");

        var order = await _db.Orders.SingleOrDefaultAsync(o => o.Id == id, ct)
            ?? throw ApiException.NotFound($"Order {id} not found.");

        // Optimistic concurrency: kalau client ngirim Version lama yang udah nggak cocok,
        // berarti ordernya baru aja diubah orang lain.
        if (request.Version.HasValue && request.Version.Value != order.Version)
            throw ApiException.Conflict("CONCURRENCY_CONFLICT",
                "Order was modified by another user. Please reload and try again.");

        if (!AllowedTransitions[order.Status].Contains(newStatus))
            throw ApiException.Conflict("INVALID_STATUS_TRANSITION",
                $"Cannot change status from {order.Status} to {newStatus}.");

        order.Status = newStatus;
        order.UpdatedAt = DateTime.UtcNow;
        order.Version++; // Naikkan token versi biar writer berikutnya harus pakai nilai yang baru

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Skenario B: dua admin nge-save hampir bersamaan.
            // EF Core mendeteksi Version di DB sudah berubah duluan, jadi yang belakangan dapat 409.
            throw ApiException.Conflict("CONCURRENCY_CONFLICT",
                "Order was modified by another user. Please reload and try again.");
        }

        return await LoadOrderResponseAsync(order.Id, ct);
    }

    public async Task<OrderResponse> CancelOrderAsync(int id, CancellationToken ct = default)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var order = await _db.Orders
                .Include(o => o.Items)
                .SingleOrDefaultAsync(o => o.Id == id, ct)
                ?? throw ApiException.NotFound($"Order {id} not found.");

            if (order.Status != OrderStatus.Pending && order.Status != OrderStatus.Confirmed)
                throw ApiException.Conflict("INVALID_STATUS_TRANSITION",
                    $"Only Pending or Confirmed orders can be cancelled. Current status: {order.Status}.");

            // Balikin stok secara atomik per produk
            foreach (var item in order.Items)
            {
                await _db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE Products SET StockQuantity = StockQuantity + {item.Quantity} WHERE Id = {item.ProductId}", ct);
            }

            order.Status = OrderStatus.Cancelled;
            order.UpdatedAt = DateTime.UtcNow;
            order.Version++; // Naikkan versi biar kalau ada dua cancel barengan, salah satunya ketolak

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Cegah double-cancel: kalau dua admin cancel barengan, tanpa Version keduanya bisa
                // balikin stok dua kali lipat. Yang kalah kena konflik di sini dan transaksinya di-rollback.
                throw ApiException.Conflict("CONCURRENCY_CONFLICT",
                    "Order was modified by another user. Please reload and try again.");
            }

            await tx.CommitAsync(ct);
            _logger.LogInformation("Order {OrderId} cancelled, stock restored", order.Id);
            return await LoadOrderResponseAsync(order.Id, ct);
        }
        catch
        {
            try { await tx.RollbackAsync(ct); } catch { /* transaksi sudah ke-rollback duluan */ }
            throw;
        }
    }

    private async Task<Order> LoadOrderAsync(int id, CancellationToken ct)
    {
        var order = await _db.Orders
            .Include(o => o.Items).ThenInclude(i => i.Product)
            .SingleOrDefaultAsync(o => o.Id == id, ct);
        return order ?? throw ApiException.NotFound($"Order {id} not found.");
    }

    private async Task<OrderResponse> LoadOrderResponseAsync(int id, CancellationToken ct)
        => OrderResponse.FromOrder(await LoadOrderAsync(id, ct));

    // Request ini kalah balapan klaim idempotency key. Karena pemenangnya commit status Completed
    // bareng sama order-nya, harusnya datanya sudah siap dibaca. Tetap kita polling sebentar buat jaga-jaga.
    private async Task<OrderResponse> WaitForReplayAsync(string key, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var record = await _db.IdempotencyRecords
                .AsNoTracking()
                .SingleOrDefaultAsync(r => r.Key == key, ct);
            if (record?.Status == "Completed" && record.ResponsePayload is not null)
            {
                _logger.LogInformation(
                    "Idempotency replay for key {Key}, returning original order {OrderId}",
                    key, record.OrderId);
                return JsonSerializer.Deserialize<OrderResponse>(record.ResponsePayload)!;
            }
            await Task.Delay(100, ct);
        }
        throw ApiException.Conflict("IDEMPOTENCY_IN_PROGRESS",
            "Another request with the same Idempotency-Key is still being processed. Please retry.");
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        var inner = ex.InnerException;
        while (inner is not null)
        {
            if (inner is SqliteException sqlite && sqlite.SqliteErrorCode == 19)
                return true; // SQLITE_CONSTRAINT (error code 19 di SQLite)
            inner = inner.InnerException;
        }
        return ex.Message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase);
    }
}
