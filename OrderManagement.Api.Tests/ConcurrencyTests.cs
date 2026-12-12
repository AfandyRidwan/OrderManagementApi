using System.Net;
using System.Net.Http.Json;
using OrderManagement.Api.Dtos;

namespace OrderManagement.Api.Tests;

public class ConcurrencyTests
{
    private static object OrderBody(string customerId, int productId, int quantity) => new
    {
        customerId,
        items = new[] { new { productId, quantity } },
        shippingAddress = "Jl. Sudirman 10, Jakarta"
    };

    private static async Task<int> GetStockAsync(HttpClient client, int productId)
    {
        var product = await client.GetFromJsonAsync<ProductResponse>($"/products/{productId}");
        return product!.StockQuantity;
    }

    private static async Task<HttpResponseMessage> PostOrderAsync(
        HttpClient client, object body, string? idempotencyKey = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/orders")
        {
            Content = JsonContent.Create(body)
        };
        if (idempotencyKey is not null)
            req.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(req);
    }

    // Skenario A: dua user order 10 unit Produk 1 di saat bersamaan, padahal stok cuma 15.
    // Harusnya cuma satu yang sukses (201) dan stok berakhir di 5 — nggak boleh minus.
    [Fact]
    public async Task ScenarioA_TwoConcurrentOrders_OnlyOneSucceeds_StockNeverNegative()
    {
        using var fixture = new ApiTestFixture();
        using var client = fixture.CreateClient();

        Assert.Equal(15, await GetStockAsync(client, 1));

        var tasks = new[]
        {
            PostOrderAsync(client, OrderBody("CUST-A", 1, 10), "scenario-a-1"),
            PostOrderAsync(client, OrderBody("CUST-B", 1, 10), "scenario-a-2")
        };
        var results = await Task.WhenAll(tasks);

        var statuses = results.Select(r => r.StatusCode).ToList();
        Assert.Contains(HttpStatusCode.Created, statuses);
        Assert.Contains(HttpStatusCode.UnprocessableEntity, statuses);
        Assert.Equal(5, await GetStockAsync(client, 1));
    }

    // Skenario B: dua admin update status order yang sama secara paralel pakai Version yang sama.
    // Satu harus menang (200), yang satunya lagi harus ditolak dengan 409 conflict.
    [Fact]
    public async Task ScenarioB_ConcurrentStatusUpdates_OnlyOneSucceeds_OtherGets409()
    {
        using var fixture = new ApiTestFixture();
        using var client = fixture.CreateClient();

        var createResp = await PostOrderAsync(client, OrderBody("CUST-B", 2, 1));
        var created = await createResp.Content.ReadFromJsonAsync<OrderResponse>();

        var confirmResp = await client.PatchAsJsonAsync($"/orders/{created!.Id}/status",
            new { status = "Confirmed", version = created.Version });
        var confirmed = await confirmResp.Content.ReadFromJsonAsync<OrderResponse>();

        // Kedua request bawa version yang sama persis lalu ditembak barengan
        var tasks = new[]
        {
            client.PatchAsJsonAsync($"/orders/{confirmed!.Id}/status",
                new { status = "Shipped", version = confirmed.Version }),
            client.PatchAsJsonAsync($"/orders/{confirmed.Id}/status",
                new { status = "Cancelled", version = confirmed.Version })
        };
        var results = await Task.WhenAll(tasks);

        var statuses = results.Select(r => r.StatusCode).ToList();
        Assert.Contains(HttpStatusCode.OK, statuses);
        Assert.Contains(HttpStatusCode.Conflict, statuses);
    }

    // Skenario C: dua POST paralel dengan Idempotency-Key yang sama persis.
    // Satu bikin order baru (201), satu lagi dapet replay (200) dengan OrderId sama dan stok cuma kepotong sekali.
    [Fact]
    public async Task ScenarioC_ConcurrentRequestsWithSameIdempotencyKey_OnlyOneOrderCreated()
    {
        using var fixture = new ApiTestFixture();
        using var client = fixture.CreateClient();

        var stockBefore = await GetStockAsync(client, 1);
        const string key = "scenario-c-same-key";

        var tasks = new[]
        {
            PostOrderAsync(client, OrderBody("CUST-C", 1, 4), key),
            PostOrderAsync(client, OrderBody("CUST-C", 1, 4), key)
        };
        var results = await Task.WhenAll(tasks);

        var statuses = results.Select(r => r.StatusCode).ToList();
        Assert.Contains(HttpStatusCode.Created, statuses);
        Assert.Contains(HttpStatusCode.OK, statuses);

        var order1 = await results[0].Content.ReadFromJsonAsync<OrderResponse>();
        var order2 = await results[1].Content.ReadFromJsonAsync<OrderResponse>();
        Assert.Equal(order1!.Id, order2!.Id);
        Assert.Equal(stockBefore - 4, await GetStockAsync(client, 1));
    }
}
