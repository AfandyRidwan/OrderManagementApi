namespace OrderManagement.Api.Middleware;

public class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-Id";
    private readonly RequestDelegate _next;
    private readonly ILogger<CorrelationIdMiddleware> _logger;

    public CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Terima correlation ID dari client, atau buat yang baru jika tidak ada.
        // Semua log yang dihasilkan selama request ini akan membawa ID tersebut,
        // sehingga tim operasional dapat melacak satu request yang sama di seluruh log.
        // ID yang sama juga akan dikembalikan pada response header dan pada setiap
        // response error sebagai traceId.
        
        var correlationId = context.Request.Headers.TryGetValue(HeaderName, out var values)
            ? values.FirstOrDefault()!
            : Guid.NewGuid().ToString();

        context.Items["CorrelationId"] = correlationId;
        context.Response.Headers[HeaderName] = correlationId;

        using (_logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        {
            _logger.LogInformation("Incoming {Method} {Path} (correlation {CorrelationId})",
                context.Request.Method, context.Request.Path, correlationId);
            await _next(context);
            _logger.LogInformation("Outgoing {StatusCode} for {Method} {Path} (correlation {CorrelationId})",
                context.Response.StatusCode, context.Request.Method, context.Request.Path, correlationId);
        }
    }
}