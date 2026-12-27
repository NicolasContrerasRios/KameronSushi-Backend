using System.Data;
using KameronSushi.Application.Pos;
using Npgsql;

namespace KameronSushi.Infrastructure.Persistence;
public sealed partial class PostgresPosStore
{
    public async Task<CreatedOrder> CollectLocalOrderAsync(long orderId, CollectLocalOrder request, long userId, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty || request.Payments is null || request.Payments.Count is < 1 or > 10 ||
            request.Payments.Any(p => p.Amount <= 0 || string.IsNullOrWhiteSpace(p.Method)))
            throw new ArgumentException("Ingresa pagos válidos e identifica la operación de cobro.");
        var payments = request.Payments.Select(p => new NormalizedPayment(NormalizePaymentMethod(p.Method), p.Amount)).ToList();
        await using var db = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var shift = await GetOpenShiftAsync(db, tx, true, ct) ?? throw new ArgumentException("Abre el turno antes de cobrar.");
        decimal total; DateTimeOffset created; int number; bool pending; Guid? previous; string status; string channel;
        await using (var read = new NpgsqlCommand("""
            SELECT total,creado_en,numero_turno,pago_pendiente,id_operacion_cobro,estado,canal_origen,id_turno
              FROM pedidos WHERE id_pedido=@id FOR UPDATE;
            """, db, tx))
        {
            read.Parameters.AddWithValue("id", orderId);
            await using var r = await read.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new ArgumentException("El pedido no existe.");
            total=r.GetDecimal(0);created=r.GetFieldValue<DateTimeOffset>(1);number=r.GetInt32(2);pending=r.GetBoolean(3);
            previous=r.IsDBNull(4)?null:r.GetGuid(4);status=r.GetString(5);channel=r.GetString(6);
            if (r.GetInt64(7)!=shift.ShiftId) throw new ArgumentException("El pedido corresponde a otro turno.");
        }
        bool hasOnlinePayment, hasApprovedPayment;
        await using (var check = new NpgsqlCommand("""
            SELECT EXISTS(SELECT 1 FROM pagos WHERE id_pedido=@id AND proveedor='mercadopago'),
                   EXISTS(SELECT 1 FROM pagos WHERE id_pedido=@id AND estado IN ('aprobado','reembolsado'));
            """, db, tx))
        {
            check.Parameters.AddWithValue("id",orderId);
            await using var reader = await check.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            hasOnlinePayment=reader.GetBoolean(0);hasApprovedPayment=reader.GetBoolean(1);
        }
        var shouldCollect=DeferredPaymentRules.ShouldCollect(pending,previous,request.RequestId,channel,status,hasOnlinePayment,hasApprovedPayment);
        var paid=payments.Sum(p=>p.Amount);
        if (shouldCollect)
        {
            DeferredPaymentRules.ValidateAmounts(total, paid, payments.Where(p=>p.Method=="efectivo").Sum(p=>p.Amount));
            await SetAuditContextAsync(db,tx,userId,"caja","Cobro de pedido por pagar",ct);
            // Android's pending manual rows describe the requested method, not money received.
            // Supersede them so the final receipt contains only the methods actually collected.
            await using (var supersede = new NpgsqlCommand("""
                UPDATE pagos SET estado='cancelado',actualizado_en=NOW(),detalle_estado='Reemplazado por cobro en caja'
                 WHERE id_pedido=@id AND proveedor='manual' AND estado='pendiente';
                """,db,tx))
            {
                supersede.Parameters.AddWithValue("id",orderId);
                await supersede.ExecuteNonQueryAsync(ct);
            }
            foreach(var payment in payments)
            {
                await using var insert=new NpgsqlCommand("""
                    INSERT INTO pagos(id_pedido,monto,metodo,estado,pagado_en,proveedor,moneda)
                    VALUES(@order,@amount,@method,'aprobado',NOW(),'manual','CLP');
                    """,db,tx);
                insert.Parameters.AddWithValue("order",orderId);insert.Parameters.AddWithValue("amount",payment.Amount);
                insert.Parameters.AddWithValue("method",payment.Method);await insert.ExecuteNonQueryAsync(ct);
            }
            await using var update=new NpgsqlCommand("""
                UPDATE pedidos SET pago_pendiente=FALSE,id_operacion_cobro=@request,id_usuario_cobro=@user
                 WHERE id_pedido=@order;
                """,db,tx);
            update.Parameters.AddWithValue("order",orderId);update.Parameters.AddWithValue("request",request.RequestId);
            update.Parameters.AddWithValue("user",userId);
            try{await update.ExecuteNonQueryAsync(ct);}
            catch(PostgresException ex) when(ex.SqlState=="23505")
            {throw new ArgumentException("El identificador de cobro ya se utilizó en otro pedido.");}
            await AwardPaidReadyOrderPointsAsync(db,tx,orderId,ct);
        }
        else
        {
            var stored=new Dictionary<string,decimal>();
            await using var sum=new NpgsqlCommand("SELECT metodo,SUM(monto) FROM pagos WHERE id_pedido=@id AND estado IN ('aprobado','reembolsado') GROUP BY metodo",db,tx);
            sum.Parameters.AddWithValue("id",orderId);
            await using(var r=await sum.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))stored[r.GetString(0)]=r.GetDecimal(1);
            var requested=payments.GroupBy(p=>p.Method).ToDictionary(g=>g.Key,g=>g.Sum(p=>p.Amount));
            if(stored.Count!=requested.Count||stored.Any(p=>!requested.TryGetValue(p.Key,out var amount)||amount!=p.Value))
                throw new ArgumentException("El pedido ya fue cobrado con otros pagos. Actualiza la lista para ver el comprobante guardado.");
            paid=stored.Values.Sum();
        }
        await tx.CommitAsync(ct);
        return new CreatedOrder(orderId,total,paid,Math.Max(paid-total,0),created,null,number);
    }
}
