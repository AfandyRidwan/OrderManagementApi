using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OrderManagement.Api.Data;
using OrderManagement.Api.Dtos;
using OrderManagement.Api.Middleware;
using OrderManagement.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// Daftarkan controller sekaligus samain format error validasi (ModelState)
// supaya bentuk JSON-nya sama persis dengan error lain dari middleware.
builder.Services.AddControllers();
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var errors = context.ModelState.Values
            .SelectMany(v => v.Errors)
            .Select(e => e.ErrorMessage);
        var traceId = context.HttpContext.Items["CorrelationId"] as string;
        var payload = new ErrorResponse
        {
            Error = new ErrorResponse.ErrorBody
            {
                Code = "VALIDATION_ERROR",
                Message = string.Join("; ", errors),
                TraceId = traceId
            }
        };
        return new BadRequestObjectResult(payload);
    };
});

// Pakai SQLite biar API bisa langsung jalan tanpa setup DB eksternal.
builder.Services.AddDbContext<AppDbContext>(options =>
{
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? "Data Source=orders.db";
    options.UseSqlite(connectionString);
    options.AddInterceptors(new SqlitePragmasInterceptor());
});

builder.Services.AddScoped<IOrderService, OrderService>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// Bikin / update database otomatis pas aplikasi start (termasuk seed data awal).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

// CorrelationId harus dipasang paling awal biar middleware error bisa ngambil traceId-nya.
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<ErrorHandlingMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Jangan redirect ke HTTPS pas lagi testing karena TestServer jalannya pakai HTTP biasa.
if (!app.Environment.IsEnvironment("Testing"))
{
    app.UseHttpsRedirection();
}

app.UseAuthorization();
app.MapControllers();

app.Run();

// Dibutuhkan biar project test (WebApplicationFactory<Program>) bisa akses class Program.
public partial class Program { }
