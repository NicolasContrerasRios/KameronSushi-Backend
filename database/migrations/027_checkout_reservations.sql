-- Reservar no crea una venta, pagos ni trabajos de cocina. Los números no se reciclan.
-- Se ejecuta en la transacción del migrador: evita inserciones de instancias antiguas
-- entre la lectura del máximo existente y el cambio del asignador.
LOCK TABLE pedidos IN SHARE ROW EXCLUSIVE MODE;

CREATE TABLE IF NOT EXISTS contadores_pedido_turno (
    id_turno BIGINT PRIMARY KEY REFERENCES turnos(id_turno),
    ultimo_numero INTEGER NOT NULL CHECK (ultimo_numero > 0)
);
INSERT INTO contadores_pedido_turno(id_turno, ultimo_numero)
SELECT id_turno, MAX(numero_turno) FROM pedidos
 WHERE id_turno IS NOT NULL AND numero_turno IS NOT NULL GROUP BY id_turno
ON CONFLICT (id_turno) DO UPDATE
 SET ultimo_numero = GREATEST(contadores_pedido_turno.ultimo_numero, EXCLUDED.ultimo_numero);

CREATE TABLE IF NOT EXISTS reservas_pedido_caja (
    id_operacion_cliente UUID PRIMARY KEY,
    id_turno BIGINT NOT NULL REFERENCES turnos(id_turno),
    numero_turno INTEGER NOT NULL CHECK (numero_turno > 0),
    id_usuario BIGINT NOT NULL REFERENCES usuarios(id_usuario),
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE(id_turno, numero_turno)
);

CREATE OR REPLACE FUNCTION siguiente_numero_pedido_turno(turno BIGINT)
RETURNS INTEGER AS $$
DECLARE numero INTEGER;
BEGIN
    -- El UPSERT serializa cajas, Android y versiones anteriores del backend.
    INSERT INTO contadores_pedido_turno(id_turno, ultimo_numero) VALUES(turno, 1)
    ON CONFLICT(id_turno) DO UPDATE
      SET ultimo_numero = contadores_pedido_turno.ultimo_numero + 1
    RETURNING ultimo_numero INTO numero;
    RETURN numero;
END;
$$ LANGUAGE plpgsql;

CREATE OR REPLACE FUNCTION asignar_numero_pedido_turno()
RETURNS TRIGGER AS $$
DECLARE reserva reservas_pedido_caja%ROWTYPE;
BEGIN
    IF NEW.id_turno IS NOT NULL AND NEW.numero_turno IS NULL THEN
        SELECT * INTO reserva FROM reservas_pedido_caja
         WHERE id_operacion_cliente = NEW.id_operacion_cliente;
        IF FOUND THEN
            IF reserva.id_turno <> NEW.id_turno THEN
                RAISE EXCEPTION 'La reserva pertenece a otro turno';
            END IF;
            NEW.numero_turno := reserva.numero_turno;
        ELSE
            NEW.numero_turno := siguiente_numero_pedido_turno(NEW.id_turno);
        END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

INSERT INTO schema_migrations(id) VALUES('027_checkout_reservations') ON CONFLICT DO NOTHING;
