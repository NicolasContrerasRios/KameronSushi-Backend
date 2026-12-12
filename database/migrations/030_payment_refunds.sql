CREATE TABLE IF NOT EXISTS reembolsos_pago (
    id_reembolso BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    id_solicitud UUID NOT NULL UNIQUE,
    id_pago BIGINT NOT NULL REFERENCES pagos(id_pago) ON DELETE RESTRICT,
    monto NUMERIC(12,0) NOT NULL CHECK (monto > 0),
    motivo VARCHAR(500) NOT NULL CHECK (BTRIM(motivo) <> ''),
    estado VARCHAR(30) NOT NULL DEFAULT 'solicitado'
        CHECK (estado IN ('solicitado', 'procesado', 'error')),
    id_usuario BIGINT NOT NULL REFERENCES usuarios(id_usuario) ON DELETE RESTRICT,
    id_reembolso_proveedor TEXT,
    id_transaccion_proveedor TEXT,
    estado_proveedor VARCHAR(50),
    ultimo_error TEXT,
    solicitado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    completado_en TIMESTAMPTZ,
    actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_reembolso_completado CHECK (
        (estado = 'procesado' AND completado_en IS NOT NULL AND id_reembolso_proveedor IS NOT NULL)
        OR (estado <> 'procesado' AND completado_en IS NULL)
    )
);

CREATE INDEX IF NOT EXISTS ix_reembolsos_pago_pago
    ON reembolsos_pago(id_pago, solicitado_en);
CREATE INDEX IF NOT EXISTS ix_reembolsos_pago_estado
    ON reembolsos_pago(estado, solicitado_en);

INSERT INTO schema_migrations(id)
VALUES('030_payment_refunds')
ON CONFLICT(id) DO NOTHING;
