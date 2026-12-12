using System.ComponentModel.DataAnnotations;

namespace OrderManagement.Api.Dtos;

public class CreateOrderItemRequest
{
    [Required]
    public int ProductId { get; set; }

    [Required]
    [Range(1, int.MaxValue, ErrorMessage = "Quantity must be at least 1.")]
    public int Quantity { get; set; }
}

public class CreateOrderRequest
{
    [Required]
    [MinLength(1)]
    public string CustomerId { get; set; } = string.Empty;

    [Required]
    [MinLength(1, ErrorMessage = "At least one item is required.")]
    public List<CreateOrderItemRequest> Items { get; set; } = new();

    [Required]
    [MinLength(1)]
    public string ShippingAddress { get; set; } = string.Empty;
}

public class UpdateStatusRequest
{
    [Required]
    public string Status { get; set; } = string.Empty;

    /// <summary>
    /// Opsional, token optimistic concurrency (nilai Version dari GET terakhir).
    /// Kalau dikirim dan ternyata sudah basi karena diubah request lain, update ditolak dengan 409.
    /// </summary>
    public int? Version { get; set; }
}

public class ListOrdersQuery
{
    public string? Status { get; set; }
    public string? CustomerId { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }

    [Range(1, int.MaxValue)]
    public int Page { get; set; } = 1;

    [Range(1, 100)]
    public int PageSize { get; set; } = 20;
}