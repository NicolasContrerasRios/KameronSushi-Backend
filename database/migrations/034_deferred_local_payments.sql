ALTER TABLE pedidos
    ADD COLUMN pago_pendiente BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN id_operacion_cobro UUID,
    ADD COLUMN id_usuario_cobro BIGINT REFERENCES usuarios(id_usuario) ON DELETE RESTRICT;
CREATE UNIQUE INDEX ux_pedido_operacion_cobro ON pedidos(id_operacion_cobro) WHERE id_operacion_cobro IS NOT NULL;
CREATE INDEX ix_pedidos_por_pagar ON pedidos(id_turno) WHERE pago_pendiente AND estado<>'cancelado';
CREATE OR REPLACE FUNCTION validar_transicion_estado_pedido()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.pago_pendiente AND OLD.canal_origen='local' AND OLD.estado<>'cancelado' AND NEW.estado='cancelado' THEN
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

INSERT INTO schema_migrations(id) VALUES('034_deferred_local_payments') ON CONFLICT(id) DO NOTHING;
