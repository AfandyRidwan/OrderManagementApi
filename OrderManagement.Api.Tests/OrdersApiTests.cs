using System.Net;
using System.Net.Http.Json;
using OrderManagement.Api.Dtos;

namespace OrderManagement.Api.Tests;

public class OrdersApiTests : IClassFixture<ApiTestFixture>
{
    private readonly HttpClient _client;

    public OrdersApiTests(ApiTestFixture fixture)
    {
        _client = fixture.CreateClient();
    }

    private static object NewOrderBody(string customerId, int productId, int quantity) => new
    {
        customerId,
        items = new[] { new { productId, quantity } },
        shippingAddress = "Jl. Merdeka 1, Bandung"
    };

    private static async Task<int> GetStockAsync(HttpClient client, int productId)
    {
        var product = await client.GetFromJsonAsync<ProductResponse>($"/products/{productId}");
        return product!.StockQuantity;
    }

    [Fact]
    public async Task CreateOrder_Returns201_AndDecrementsStock()
    {
        var stockBefore = await GetStockAsync(_client, 2);

        var response = await _client.PostAsJsonAsync("/orders", NewOrderBody("CUST-001", 2, 5));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await response.Content.ReadFromJsonAsync<OrderResponse>();
        Assert.NotNull(order);
        Assert.Equal("Pending", order!.Status);
        Assert.Equal(5 * 150000m, order.TotalAmount);
        Assert.Equal(stockBefore - 5, await GetStockAsync(_client, 2));
    }

    [Fact]
    public async Task CreateOrder_InsufficientStock_Returns422()
    {
        // Produk 3 di seed data stoknya memang 0
        var response = await _client.PostAsJsonAsync("/orders", NewOrderBody("CUST-002", 3, 1));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("INSUFFICIENT_STOCK", error!.Error.Code);
    }

    [Fact]
    public async Task CreateOrder_ProductNotFound_Returns400()
    {
        var response = await _client.PostAsJsonAsync("/orders", NewOrderBody("CUST-003", 9999, 1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("INVALID_PRODUCT", error!.Error.Code);
    }

    [Fact]
    public async Task CreateOrder_EmptyItems_Returns400()
    {
        var response = await _client.PostAsJsonAsync("/orders", new
        {
            customerId = "CUST-004",
            items = Array.Empty<object>(),
            shippingAddress = "Jl. Asia Afrika 10, Bandung"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("VALIDATION_ERROR", error!.Error.Code);
    }

    [Fact]
    public async Task GetOrder_NotFound_Returns404()
    {
        var response = await _client.GetAsync("/orders/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("NOT_FOUND", error!.Error.Code);
    }

    [Fact]
    public async Task ListOrders_FiltersAndPaginates()
    {
        var customerId = $"CUST-LIST-{Guid.NewGuid():N}";
        await _client.PostAsJsonAsync("/orders", NewOrderBody(customerId, 2, 1));
        await _client.PostAsJsonAsync("/orders", NewOrderBody(customerId, 2, 1));
        await _client.PostAsJsonAsync("/orders", NewOrderBody(customerId, 2, 1));

        var page1 = await _client.GetFromJsonAsync<PagedResult<OrderResponse>>(
            $"/orders?customerId={customerId}&status=Pending&page=1&pageSize=2");

        Assert.NotNull(page1);
        Assert.Equal(2, page1!.Items.Count);
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(2, page1.TotalPages);
    }

    [Fact]
    public async Task UpdateStatus_ValidTransition_Returns200()
    {
        var createResp = await _client.PostAsJsonAsync("/orders", NewOrderBody("CUST-005", 2, 1));
        var created = await createResp.Content.ReadFromJsonAsync<OrderResponse>();

        var patchResp = await _client.PatchAsJsonAsync($"/orders/{created!.Id}/status",
            new { status = "Confirmed", version = created.Version });

        Assert.Equal(HttpStatusCode.OK, patchResp.StatusCode);
        var updated = await patchResp.Content.ReadFromJsonAsync<OrderResponse>();
        Assert.Equal("Confirmed", updated!.Status);
        Assert.Equal(created.Version + 1, updated.Version);
    }

    [Fact]
    public async Task UpdateStatus_InvalidTransition_Returns409()
    {
        var createResp = await _client.PostAsJsonAsync("/orders", NewOrderBody("CUST-006", 2, 1));
        var created = await createResp.Content.ReadFromJsonAsync<OrderResponse>();

        // Pending -> Shipped langsung lompat tanpa lewat Confirmed: harusnya ditolak 409
        var patchResp = await _client.PatchAsJsonAsync($"/orders/{created!.Id}/status",
            new { status = "Shipped", version = created.Version });

        Assert.Equal(HttpStatusCode.Conflict, patchResp.StatusCode);
        var error = await patchResp.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("INVALID_STATUS_TRANSITION", error!.Error.Code);
    }

    [Fact]
    public async Task CancelOrder_RestoresStock()
    {
        var createResp = await _client.PostAsJsonAsync("/orders", NewOrderBody("CUST-007", 2, 3));
        var created = await createResp.Content.ReadFromJsonAsync<OrderResponse>();
        var stockAfterOrder = await GetStockAsync(_client, 2);

        var cancelResp = await _client.PostAsync($"/orders/{created!.Id}/cancel", null);

        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        var cancelled = await cancelResp.Content.ReadFromJsonAsync<OrderResponse>();
        Assert.Equal("Cancelled", cancelled!.Status);
        Assert.Equal(stockAfterOrder + 3, await GetStockAsync(_client, 2));
    }

    [Fact]
    public async Task CancelOrder_SecondCancel_Returns409()
    {
        var createResp = await _client.PostAsJsonAsync("/orders", NewOrderBody("CUST-008", 2, 1));
        var created = await createResp.Content.ReadFromJsonAsync<OrderResponse>();

        var firstCancel = await _client.PostAsync($"/orders/{created!.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, firstCancel.StatusCode);

        var secondCancel = await _client.PostAsync($"/orders/{created.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, secondCancel.StatusCode);
    }

    [Fact]
    public async Task CreateOrder_SameIdempotencyKey_Replays200WithSameOrder()
    {
        var key = $"idem-{Guid.NewGuid():N}";
        using var req1 = new HttpRequestMessage(HttpMethod.Post, "/orders")
        {
            Content = JsonContent.Create(NewOrderBody("CUST-009", 2, 2))
        };
        req1.Headers.Add("Idempotency-Key", key);
        var resp1 = await _client.SendAsync(req1);
        Assert.Equal(HttpStatusCode.Created, resp1.StatusCode);
        var order1 = await resp1.Content.ReadFromJsonAsync<OrderResponse>();
        var stockAfterFirst = await GetStockAsync(_client, 2);

        using var req2 = new HttpRequestMessage(HttpMethod.Post, "/orders")
        {
            Content = JsonContent.Create(NewOrderBody("CUST-009", 2, 2))
        };
        req2.Headers.Add("Idempotency-Key", key);
        var resp2 = await _client.SendAsync(req2);

        Assert.Equal(HttpStatusCode.OK, resp2.StatusCode);
        var order2 = await resp2.Content.ReadFromJsonAsync<OrderResponse>();
        Assert.Equal(order1!.Id, order2!.Id);
        // Stok nggak boleh kepotong dua kali pas replay
        Assert.Equal(stockAfterFirst, await GetStockAsync(_client, 2));
    }

    [Fact]
    public async Task ErrorResponse_HasStandardEnvelope_AndCorrelationId()
    {
        const string correlationId = "test-corr-12345";
        using var req = new HttpRequestMessage(HttpMethod.Get, "/orders/888888");
        req.Headers.Add("X-Correlation-Id", correlationId);

        var response = await _client.SendAsync(req);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("X-Correlation-Id", out var headerValues));
        Assert.Equal(correlationId, headerValues.Single());

        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.NotNull(error?.Error);
        Assert.Equal("NOT_FOUND", error!.Error.Code);
        Assert.Equal(correlationId, error.Error.TraceId);
    }
}
