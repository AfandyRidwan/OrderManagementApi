using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OrderManagement.Api.Dtos;
using OrderManagement.Api.Services;

namespace OrderManagement.Api.Middleware;

/// <summary>
/// Satu tempat terpusat yang mengubah semua jenis kegagalan/error menjadi
/// format respons error yang sama:
/// { "error": { "code", "message", "traceId" } }.
/// </summary>

public class ErrorHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ErrorHandlingMiddleware> _logger;

    public ErrorHandlingMiddleware(RequestDelegate next, ILogger<ErrorHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            await HandleAsync(context, ex);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private async Task HandleAsync(HttpContext context, Exception ex)
    {
        var traceId = context.Items["CorrelationId"] as string;
        var (statusCode, code, message) = ex switch
        {
            ApiException api => (api.StatusCode, api.Code, api.Message),
            DbUpdateConcurrencyException => (409, "CONCURRENCY_CONFLICT",
                "The resource was modified by another request. Please reload and try again."),
            _ => (500, "INTERNAL_ERROR", "An unexpected error occurred.")
        };

        if (statusCode == 500)
            _logger.LogError(ex, "Unhandled error (correlation {CorrelationId})", traceId);
        else
            _logger.LogWarning(ex, "Request failed {StatusCode} {Code} (correlation {CorrelationId})",
                statusCode, code, traceId);

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";
        var payload = JsonSerializer.Serialize(new ErrorResponse
        {
            Error = new ErrorResponse.ErrorBody { Code = code, Message = message, TraceId = traceId }
        }, JsonOptions);
        await context.Response.WriteAsync(payload);
    }
}