using System.Text.Json;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Ordering;
using Npgsql;
using NpgsqlTypes;

namespace KameronSushi.Infrastructure.Persistence;

public sealed class PostgresOrderingStore(NpgsqlDataSource dataSource) : IOrderingStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record Snapshot(OrderingSchedule Schedule, OrderingOverride Control, OrderingShift? Shift, DateTimeOffset Now)
    {
        public OrderingConfiguration Result => new(Schedule, OrderingPolicy.Evaluate(Schedule, Control, Shift, Now));
    }

    internal static async Task<Snapshot> ReadAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken token, bool exclusive = false)
    {
        OrderingSchedule schedule;
        OrderingOverride control;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT horario::text, turno_control, pausado, extendido_hasta FROM configuracion_recepcion WHERE id=1" +
                (transaction is null ? ";" : exclusive ? " FOR UPDATE;" : " FOR SHARE;");
            await using var reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) throw new InvalidOperationException("No existe la configuración de recepción.");
            schedule = JsonSerializer.Deserialize<OrderingSchedule>(reader.GetString(0), Json)!;
            control = new(reader.IsDBNull(1) ? null : reader.GetInt64(1), reader.GetBoolean(2),
                reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3));
        }
        OrderingShift? shift = null;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT id_turno,abierto_en,espera_minima_minutos,espera_maxima_minutos FROM turnos WHERE estado='abierto' LIMIT 1;";
            await using var reader = await command.ExecuteReaderAsync(token);
            if (await reader.ReadAsync(token)) shift = new(reader.GetInt64(0), reader.GetFieldValue<DateTimeOffset>(1),
                reader.IsDBNull(2) ? null : reader.GetInt32(2), reader.IsDBNull(3) ? null : reader.GetInt32(3));
        }
        return new(schedule, control, shift, DateTimeOffset.UtcNow);
    }

    public async Task<OrderingConfiguration> GetAsync(CancellationToken token)
    {
        await using var connection = await dataSource.OpenConnectionAsync(token);
        return (await ReadAsync(connection, null, token)).Result;
    }

    public async Task<OrderingConfiguration> SaveAsync(OrderingSchedule schedule, CancellationToken token)
    {
        OrderingPolicy.Validate(schedule);
        await using var command = dataSource.CreateCommand("UPDATE configuracion_recepcion SET horario=@json,actualizado_en=NOW() WHERE id=1;");
        command.Parameters.AddWithValue("json", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(schedule, Json));
        await command.ExecuteNonQueryAsync(token);
        return await GetAsync(token);
    }

    internal static async Task EnsureAcceptingAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, long shiftId, CancellationToken token)
    {
        var snapshot = await ReadAsync(connection, transaction, token);
        var status = snapshot.Result.Status;
        if (snapshot.Shift?.Id != shiftId || !status.IsOpen)
            throw new ArgumentException("LOCAL_CLOSED: " + status.Reason);
    }

    public async Task<OrderingConfiguration> ControlAsync(OrderingControl request, CancellationToken token)
    {
        await using var connection = await dataSource.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        var snapshot = await ReadAsync(connection, transaction, token, exclusive: true);
        var shift = snapshot.Shift ?? throw new ArgumentException("Abre un turno antes de cambiar la recepción.");
        var status = snapshot.Result.Status;
        bool paused = snapshot.Control.ShiftId == shift.Id && snapshot.Control.Paused;
        DateTimeOffset? extended = snapshot.Control.ShiftId == shift.Id ? snapshot.Control.ExtendedUntil : null;
        switch (request.Action)
        {
            case "pause": paused = true; break;
            case "resume": paused = false; break;
            case "extend":
                if (!snapshot.Schedule.Enabled || status.ClosesAt is null || status.StaleShift ||
                    request.Minutes is < 1 or > 120)
                    throw new ArgumentException("Amplía entre 1 y 120 minutos durante el horario del turno actual.");
                var basis = status.AcceptingUntil > snapshot.Now ? status.AcceptingUntil.Value : snapshot.Now;
                extended = basis.AddMinutes(request.Minutes);
                if (extended > status.ClosesAt.Value.AddHours(2))
                    throw new ArgumentException("La ampliación no puede superar dos horas después del cierre configurado.");
                paused = false;
                break;
            default: throw new ArgumentException("Acción de recepción inválida.");
        }
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE configuracion_recepcion SET turno_control=@shift,pausado=@paused,extendido_hasta=@extended,actualizado_en=NOW() WHERE id=1;";
        command.Parameters.AddWithValue("shift", shift.Id);
        command.Parameters.AddWithValue("paused", paused);
        command.Parameters.Add("extended", NpgsqlDbType.TimestampTz).Value = extended is null ? DBNull.Value : extended.Value;
        await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
        return await GetAsync(token);
    }
}
