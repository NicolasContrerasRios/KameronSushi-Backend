-- Executed in the application's migration transaction.
-- Entregado is the terminal operational state at dispatch, not proof of receipt.
ALTER TABLE pedidos DROP CONSTRAINT IF EXISTS ck_pedido_estado;
ALTER TABLE pedidos ADD CONSTRAINT ck_pedido_estado CHECK (estado IN (
    'borrador','pendiente_pago','confirmado','en_preparacion','listo','en_reparto','entregado','cancelado'));

CREATE OR REPLACE FUNCTION validar_transicion_estado_pedido()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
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

SELECT set_config('kameron.origen','migracion',true),
       set_config('kameron.motivo','Cierre operativo del pedido al despachar delivery',true);
UPDATE pedidos SET estado='entregado' WHERE estado='en_reparto' AND tipo_entrega='delivery';
SELECT set_config('kameron.origen','',true), set_config('kameron.motivo','',true);

INSERT INTO schema_migrations(id) VALUES('026_delivery_dispatch_completion') ON CONFLICT(id) DO NOTHING;
