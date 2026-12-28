CREATE TABLE IF NOT EXISTS configuracion_aderezos_producto (
    id_producto BIGINT PRIMARY KEY REFERENCES productos(id_producto) ON DELETE CASCADE,
    habilitada BOOLEAN NOT NULL DEFAULT FALSE,
    opciones JSONB NOT NULL DEFAULT '[]'::jsonb,
    actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_aderezos_opciones CHECK (jsonb_typeof(opciones) = 'array' AND jsonb_array_length(opciones) <= 12)
);
-- No backfill: products without explicit settings retain the legacy free condiment choices.
INSERT INTO schema_migrations(id) VALUES ('036_product_condiments') ON CONFLICT DO NOTHING;
