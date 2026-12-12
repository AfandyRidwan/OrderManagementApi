using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace OrderManagement.Api.Data;

/// <summary>
/// SQLite bawaan mudah mengalami error 'database is locked' saat banyak akses bersamaan.
/// Dengan mengaktifkan WAL dan timeout 10 detik, request akan menunggu antrian agar aplikasi lebih stabil
/// dan mencegah gagal saat ada banyak user atau proses yang akses DB secara bersamaan.
/// </summary>

public class SqlitePragmasInterceptor : DbConnectionInterceptor
{
    private const string Pragmas = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=10000; PRAGMA foreign_keys=ON;";

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = connection.CreateCommand();
        command.CommandText = Pragmas;
        command.ExecuteNonQuery();
        base.ConnectionOpened(connection, eventData);
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = Pragmas;
        await command.ExecuteNonQueryAsync(cancellationToken);
        await base.ConnectionOpenedAsync(connection, eventData, cancellationToken);
    }
    
}