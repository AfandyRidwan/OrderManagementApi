using Microsoft.AspNetCore.Mvc;
using OrderManagement.Api.Dtos;
using OrderManagement.Api.Services;

namespace OrderManagement.Api.Controllers;

[ApiController]
[Route("orders")]
public class OrdersController : ControllerBase
{
    private readonly IOrderService _orders;
    private readonly ILogger<OrdersController> _logger;

    public OrdersController(IOrderService orders, ILogger<OrdersController> logger)
    {
        _orders = orders;
        _logger = logger;
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateOrderRequest request, CancellationToken ct)
    {
        var key = Request.Headers.TryGetValue("Idempotency-Key", out var values)
            ? values.FirstOrDefault()
            : null;

        var (response, isReplay) = await _orders.CreateOrderAsync(request, key, ct);
        _logger.LogInformation("POST /orders -> order {OrderId} (replay: {IsReplay})", response.Id, isReplay);

        // Permintaan yang sama pernah diproses sebelumnya (replay).
        // Kembalikan hasil yang sama seperti saat request pertama,
        // tetapi gunakan status 200 (OK) alih-alih 201 (Created)
        // agar client tahu bahwa ini adalah pengulangan request,
        // bukan pembuatan data baru.
        
        return isReplay
            ? Ok(response)
            : CreatedAtAction(nameof(GetById), new { id = response.Id }, response);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct)
        => Ok(await _orders.GetOrderAsync(id, ct));

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] ListOrdersQuery query, CancellationToken ct)
        => Ok(await _orders.ListOrdersAsync(query, ct));

    [HttpPatch("{id:int}/status")]
    public async Task<IActionResult> UpdateStatus(int id, [FromBody] UpdateStatusRequest request, CancellationToken ct)
        => Ok(await _orders.UpdateStatusAsync(id, request, ct));

    [HttpPost("{id:int}/cancel")]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
        => Ok(await _orders.CancelOrderAsync(id, ct));
}