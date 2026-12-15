CREATE TABLE solicitudes_preparacion (
    id_solicitud UUID PRIMARY KEY,
    id_cliente BIGINT NOT NULL REFERENCES clientes(id_cliente) ON DELETE CASCADE,
    id_turno BIGINT NOT NULL REFERENCES turnos(id_turno) ON DELETE RESTRICT,
    nombre_cliente TEXT NOT NULL,
    tipo_entrega TEXT NOT NULL CHECK (tipo_entrega IN ('retiro','delivery')),
    detalle TEXT NOT NULL,
    total NUMERIC(12,0) NOT NULL CHECK (total >= 0),
    huella TEXT NOT NULL,
    estado TEXT NOT NULL DEFAULT 'pendiente' CHECK (estado IN ('pendiente','respondida','aceptada','rechazada','cancelada','vencida','convertida')),
    minutos_min INTEGER,
    minutos_max INTEGER,
    version BIGINT NOT NULL DEFAULT 1,
    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    vence_en TIMESTAMPTZ NOT NULL DEFAULT NOW() + INTERVAL '15 minutes',
    respondido_por BIGINT REFERENCES usuarios(id_usuario) ON DELETE RESTRICT,
    id_pedido BIGINT UNIQUE REFERENCES pedidos(id_pedido) ON DELETE RESTRICT,
    CHECK ((minutos_min IS NULL AND minutos_max IS NULL) OR (minutos_min BETWEEN 1 AND 240 AND minutos_max BETWEEN minutos_min AND 240))
);
CREATE INDEX ix_solicitudes_pendientes ON solicitudes_preparacion(estado,vence_en);
CREATE INDEX ix_solicitudes_cliente ON solicitudes_preparacion(id_cliente,creado_en DESC);
INSERT INTO schema_migrations(id) VALUES('031_preparation_requests') ON CONFLICT(id) DO NOTHING;
