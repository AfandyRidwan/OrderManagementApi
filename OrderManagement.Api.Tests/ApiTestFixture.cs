using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace OrderManagement.Api.Tests;

// Jalankan API beneran secara in-memory (TestServer) pakai file SQLite sementara,
// jadi test-nya menguji pipeline HTTP, database, dan concurrency asli — bukan mock.
public class ApiTestFixture : WebApplicationFactory<Program>
{
    public string DbPath { get; } = Path.Combine(
        Path.GetTempPath(), $"orders-test-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = $"Data Source={DbPath}"
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            // Bersihin file SQLite sementara beserta file WAL/SHM-nya setelah test selesai
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(DbPath + suffix); } catch { /* abaikan kalau file masih ke-lock sebentar */ }
            }
        }
    }
}
