-- Recover unpaid Android orders in the current open shift only. Never reinterpret
-- historical closed shifts, approved payments, refunds or online checkouts.
UPDATE pedidos p SET pago_pendiente=TRUE
  FROM turnos t
 WHERE p.id_turno=t.id_turno AND t.estado='abierto'
   AND p.canal_origen='web' AND p.total>0 AND NOT p.pago_pendiente
   AND p.estado IN ('en_preparacion','listo','en_reparto','entregado')
   AND EXISTS(SELECT 1 FROM pagos x WHERE x.id_pedido=p.id_pedido AND x.proveedor='manual' AND x.estado='pendiente')
   AND NOT EXISTS(SELECT 1 FROM pagos x WHERE x.id_pedido=p.id_pedido AND (x.proveedor='mercadopago' OR x.estado IN ('aprobado','reembolsado')));

CREATE OR REPLACE FUNCTION validar_transicion_estado_pedido()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.pago_pendiente AND OLD.canal_origen IN ('local','web') AND OLD.estado<>'cancelado' AND NEW.estado='cancelado' THEN
        RETURN NEW;
    END IF;
    -- Compatibility with an older API instance during a rolling deployment.
    IF NEW.estado='en_reparto' AND NEW.tipo_entrega='delivery' THEN
        NEW.estado := 'entregado';
    END IF;
    IF NEW.estado = OLD.estado THEN RETURN NEW; END IF;
    IF NOT (
        (OLD.estado='borrador' AND NEW.estado IN ('pendiente_pago','en_preparacion','cancelado')) OR
        (OLD.estado='pendiente_pago' AND NEW.estado IN ('en_preparacion','cancelado')) OR
        (OLD.estado='confirmado' AND NEW.estado IN ('en_preparacion','cancelado')) OR
        (OLD.estado='en_preparacion' AND NEW.estado IN ('listo','cancelado')) OR
        (OLD.estado IN ('listo','en_reparto') AND NEW.estado='entregado' AND NEW.tipo_entrega='delivery')
    ) THEN
        RAISE EXCEPTION 'Transición de pedido no permitida: % -> %', OLD.estado, NEW.estado;
    END IF;
    IF NEW.estado='listo' THEN NEW.listo_en := COALESCE(NEW.listo_en,NOW()); END IF;
    RETURN NEW;
END; $$;

INSERT INTO schema_migrations(id) VALUES('035_android_deferred_payments') ON CONFLICT(id) DO NOTHING;
