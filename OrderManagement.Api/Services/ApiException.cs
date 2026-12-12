namespace OrderManagement.Api.Services;

/// <summary>Class/exception ini digunakan untuk mewakili error bisnis
/// yang nantinya akan diterjemahkan langsung menjadi kode error HTTP saat dikirim ke client/API consumer
/// </summary>
public class ApiException : Exception
{
    public int StatusCode { get; }
    public string Code { get; }

    public ApiException(int statusCode, string code, string message) : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public static ApiException NotFound(string message) => new(404, "NOT_FOUND", message);
    public static ApiException Conflict(string code, string message) => new(409, code, message);
    public static ApiException Unprocessable(string code, string message) => new(422, code, message);
    public static ApiException BadRequest(string code, string message) => new(400, code, message);
}
