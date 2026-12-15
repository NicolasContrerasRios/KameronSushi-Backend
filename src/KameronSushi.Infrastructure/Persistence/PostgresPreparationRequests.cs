using System.Data;
using KameronSushi.Application.Pos;
using Npgsql;
using NpgsqlTypes;

namespace KameronSushi.Infrastructure.Persistence;

public sealed partial class PostgresPosStore
{
    private const string PreparationColumns = """
        id_solicitud,id_cliente,nombre_cliente,tipo_entrega,detalle,total,
        CASE WHEN (vence_en<=NOW() OR NOT EXISTS(SELECT 1 FROM turnos t WHERE t.id_turno=solicitudes_preparacion.id_turno AND t.estado='abierto'))
          AND estado IN ('pendiente','respondida','aceptada') THEN 'vencida' ELSE estado END,
        minutos_min,minutos_max,version,creado_en,vence_en
        """;
    private static PreparationRequest ReadPreparation(NpgsqlDataReader r) => new(
        r.GetGuid(0),r.GetInt64(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetDecimal(5),r.GetString(6),
        r.IsDBNull(7)?null:r.GetInt32(7),r.IsDBNull(8)?null:r.GetInt32(8),r.GetInt64(9),
        r.GetFieldValue<DateTimeOffset>(10),r.GetFieldValue<DateTimeOffset>(11));

    private static async Task<PreparationRequest?> ReadPreparationAsync(NpgsqlConnection db,NpgsqlTransaction? tx,Guid id,long? owner,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand($"SELECT {PreparationColumns} FROM solicitudes_preparacion WHERE id_solicitud=@id AND (@owner IS NULL OR id_cliente=@owner)",db,tx);
        command.Parameters.AddWithValue("id",id);
        command.Parameters.Add("owner",NpgsqlDbType.Bigint).Value=(object?)owner??DBNull.Value;
        await using var reader=await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)?ReadPreparation(reader):null;
    }

    public async Task<PreparationRequest?> GetPreparationRequestAsync(Guid id,long customerId,CancellationToken token)
    {
        await using var db=await dataSource.OpenConnectionAsync(token);
        return await ReadPreparationAsync(db,null,id,customerId,token);
    }

    public async Task<IReadOnlyList<PreparationRequest>> GetPreparationRequestsAsync(CancellationToken token)
    {
        await using var db=await dataSource.OpenConnectionAsync(token);
        await using var command=new NpgsqlCommand($"SELECT {PreparationColumns} FROM solicitudes_preparacion WHERE estado IN ('pendiente','respondida','aceptada') AND vence_en>NOW() AND EXISTS(SELECT 1 FROM turnos t WHERE t.id_turno=solicitudes_preparacion.id_turno AND t.estado='abierto') ORDER BY (estado='pendiente') DESC,creado_en LIMIT 100",db);
        var result=new List<PreparationRequest>();
        await using var reader=await command.ExecuteReaderAsync(token);
        while(await reader.ReadAsync(token))result.Add(ReadPreparation(reader));
        return result;
    }

    public async Task<PreparationRequest> CreatePreparationRequestAsync(CreateCustomerOrder request,long customerId,CancellationToken token)
    {
        if(request.ClientOrderId==Guid.Empty || request.Items is null || request.Items.Count>100 ||
            request.Items.Any(i=>i.Quantity is <1 or >100) || (request.Items.Count==0 && (request.Rewards?.Count??0)==0) ||
            (request.Rewards?.Count??0)>20 || request.Rewards?.Any(r=>r.Quantity is <1 or >20)==true)
            throw new ArgumentException("La solicitud debe contener productos y cantidades válidas.");
        var name=RequiredCustomerText(request.Customer?.Name,"nombre",150);
        var phone=RequiredCustomerText(request.Customer?.Phone,"teléfono",20);
        if(NormalizeOptionalContactPhone(phone) is null)throw new ArgumentException("Ingresa un teléfono válido.");
        if(request.DeliveryType is not ("retiro" or "delivery"))throw new ArgumentException("Tipo de entrega inválido.");
        if(request.DeliveryType=="delivery") {
            var address=request.Delivery??throw new ArgumentException("Falta la dirección de entrega.");
            _=RequiredCustomerText(address.Street,"calle",150);_=RequiredCustomerText(address.Number,"número",20);
            if(!string.Equals(address.County?.Trim(),"La Serena",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Delivery solo dentro de La Serena.");
            if(address.Reference?.Length>1000)throw new ArgumentException("Referencia de entrega demasiado larga.");
        }
        await using var db=await dataSource.OpenConnectionAsync(token);
        await using var tx=await db.BeginTransactionAsync(token);
        await using(var gate=new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('solicitud:' || @owner::text,0))",db,tx)) {
            gate.Parameters.AddWithValue("owner",customerId);await gate.ExecuteNonQueryAsync(token);
        }
        var existing=await ReadPreparationAsync(db,tx,request.ClientOrderId,null,token);
        var hash=PreparationRules.Fingerprint(request);
        if(existing is not null) {
            await using var check=new NpgsqlCommand("SELECT huella FROM solicitudes_preparacion WHERE id_solicitud=@id",db,tx);check.Parameters.AddWithValue("id",request.ClientOrderId);
            if(existing.CustomerId!=customerId || (string?)await check.ExecuteScalarAsync(token)!=hash)throw new ArgumentException("Utiliza una solicitud nueva para el pedido modificado.");
            await tx.CommitAsync(token);return existing;
        }
        var shift=await GetOpenShiftIdAsync(db,tx,token)??throw new ArgumentException("LOCAL_CLOSED: El local está cerrado.");
        await PostgresOrderingStore.EnsureAcceptingAsync(db,tx,shift,token);
        var descriptions=new List<string>();decimal total=0;
        foreach(var item in request.Items) {
            var valid=await ValidateItemAsync(db,tx,item,false,token);
            descriptions.Add($"{valid.Quantity} x {valid.Name}"+(string.IsNullOrWhiteSpace(valid.Details)?"":"\n"+valid.Details));total+=valid.Quantity*valid.UnitPrice;
        }
        foreach(var reward in request.Rewards??[]) {
            var valid=await ValidateRewardAsync(db,tx,reward,token);
            descriptions.Add($"{valid.Quantity} x {valid.Name} (canje con puntos)");
        }
        if(request.DeliveryType=="delivery") {
            total+=KameronSushi.Shared.DeliveryZones.GetFee(request.Delivery!.Zone);
            descriptions.Add($"Entrega: {request.Delivery.Street} {request.Delivery.Number}, {request.Delivery.Zone}. {request.Delivery.Reference}");
        }
        await using(var cancel=new NpgsqlCommand("UPDATE solicitudes_preparacion SET estado='cancelada',version=version+1 WHERE id_cliente=@owner AND estado IN ('pendiente','respondida','aceptada')",db,tx)) {
            cancel.Parameters.AddWithValue("owner",customerId);await cancel.ExecuteNonQueryAsync(token);
        }
        await using(var insert=new NpgsqlCommand("""
            INSERT INTO solicitudes_preparacion(id_solicitud,id_cliente,id_turno,nombre_cliente,tipo_entrega,detalle,total,huella)
            VALUES(@id,@owner,@shift,@name,@delivery,@details,@total,@hash)
            """,db,tx)) {
            insert.Parameters.AddWithValue("id",request.ClientOrderId);insert.Parameters.AddWithValue("owner",customerId);insert.Parameters.AddWithValue("shift",shift);
            insert.Parameters.AddWithValue("name",name);insert.Parameters.AddWithValue("delivery",request.DeliveryType);
            insert.Parameters.AddWithValue("details",string.Join("\n\n",descriptions));insert.Parameters.AddWithValue("total",total);insert.Parameters.AddWithValue("hash",hash);
            await insert.ExecuteNonQueryAsync(token);
        }
        var result=(await ReadPreparationAsync(db,tx,request.ClientOrderId,customerId,token))!;await tx.CommitAsync(token);return result;
    }

    public async Task<PreparationRequest?> AnswerPreparationRequestAsync(Guid id,AnswerPreparationRequest answer,long userId,CancellationToken token)
    {
        PreparationRules.ValidateAnswer(answer);
        await using var db=await dataSource.OpenConnectionAsync(token);await using var tx=await db.BeginTransactionAsync(token);
        await using var command=new NpgsqlCommand("""
            UPDATE solicitudes_preparacion SET estado=@state,minutos_min=@min,minutos_max=@max,respondido_por=@user,
              version=version+1,vence_en=NOW()+INTERVAL '10 minutes'
            WHERE id_solicitud=@id AND estado='pendiente' AND version=@version AND vence_en>NOW()
              AND EXISTS(SELECT 1 FROM turnos WHERE id_turno=solicitudes_preparacion.id_turno AND estado='abierto')
            """,db,tx);
        command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("version",answer.Version);command.Parameters.AddWithValue("user",userId);
        command.Parameters.AddWithValue("state",answer.Reject?"rechazada":"respondida");
        command.Parameters.Add("min",NpgsqlDbType.Integer).Value=answer.Reject?DBNull.Value:answer.MinMinutes;
        command.Parameters.Add("max",NpgsqlDbType.Integer).Value=answer.Reject?DBNull.Value:answer.MaxMinutes;
        if(await command.ExecuteNonQueryAsync(token)==0)throw new ArgumentException("La solicitud venció, se canceló o ya fue respondida en otra caja. Actualiza la lista.");
        var result=await ReadPreparationAsync(db,tx,id,null,token);await tx.CommitAsync(token);return result;
    }

    public async Task<PreparationRequest?> DecidePreparationRequestAsync(Guid id,DecidePreparationRequest decision,long customerId,CancellationToken token)
    {
        await using var db=await dataSource.OpenConnectionAsync(token);await using var tx=await db.BeginTransactionAsync(token);
        var existing=await ReadPreparationAsync(db,tx,id,customerId,token);if(existing is null)return null;
        if(decision.Accept && existing.Status=="aceptada" && existing.Version==decision.Version){await tx.CommitAsync(token);return existing;}
        await using var command=new NpgsqlCommand("""
            UPDATE solicitudes_preparacion SET estado=@state,version=version+1
            WHERE id_solicitud=@id AND id_cliente=@owner AND version=@version AND vence_en>NOW()
              AND ((@accept AND estado='respondida') OR (NOT @accept AND estado IN ('pendiente','respondida','aceptada')))
            """,db,tx);
        command.Parameters.AddWithValue("id",id);command.Parameters.AddWithValue("owner",customerId);command.Parameters.AddWithValue("version",decision.Version);
        command.Parameters.AddWithValue("accept",decision.Accept);command.Parameters.AddWithValue("state",decision.Accept?"aceptada":"cancelada");
        if(await command.ExecuteNonQueryAsync(token)==0)throw new ArgumentException("La solicitud cambió o venció. Actualiza el tiempo antes de continuar.");
        var result=await ReadPreparationAsync(db,tx,id,customerId,token);await tx.CommitAsync(token);return result;
    }

    private static async Task<PreparationRequest> LockAcceptedPreparationAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        CreateCustomerOrder order,long? owner,long shiftId,decimal total,CancellationToken ct)
    {
        if(owner is null || order.PreparationRequestId is null)throw new ArgumentException("WAIT_CONFIRMATION: Consulta y acepta el tiempo de preparación antes de pagar. Actualiza la aplicación si no aparece esta opción.");
        await using var command=new NpgsqlCommand($"SELECT {PreparationColumns},huella,id_turno,NOW() FROM solicitudes_preparacion WHERE id_solicitud=@id AND id_cliente=@owner FOR UPDATE",db,tx);
        command.Parameters.AddWithValue("id",order.PreparationRequestId.Value);command.Parameters.AddWithValue("owner",owner.Value);
        await using var reader=await command.ExecuteReaderAsync(ct);
        if(!await reader.ReadAsync(ct))throw new ArgumentException("WAIT_CONFIRMATION: La solicitud no está disponible para esta cuenta.");
        var request=ReadPreparation(reader);
        PreparationRules.EnsureAccepted(request,owner.Value,reader.GetString(12),PreparationRules.Fingerprint(order),total,reader.GetFieldValue<DateTimeOffset>(14));
        if(reader.GetInt64(13)!=shiftId)throw new ArgumentException("WAIT_CONFIRMATION: La solicitud corresponde a un turno anterior. Consulta el tiempo nuevamente.");
        return request;
    }
}
