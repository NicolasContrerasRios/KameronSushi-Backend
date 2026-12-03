ALTER TABLE salsas ADD COLUMN IF NOT EXISTS incluida BOOLEAN NOT NULL DEFAULT TRUE;
ALTER TABLE salsas ADD COLUMN IF NOT EXISTS id_producto_extra BIGINT REFERENCES productos(id_producto);
CREATE UNIQUE INDEX IF NOT EXISTS ux_salsa_producto_extra ON salsas(id_producto_extra);

INSERT INTO categorias(nombre_categoria,descripcion_categoria,orden)
VALUES('Salsas extras','Porciones adicionales de salsa con precio propio',99)
ON CONFLICT(nombre_categoria) DO NOTHING;

INSERT INTO salsas(nombre,descripcion,activa,incluida)
SELECT 'Acevichada','Salsa extra, disponible cuando el local la prepara',FALSE,FALSE
WHERE NOT EXISTS(SELECT 1 FROM salsas WHERE lower(nombre) IN ('acevichada','asevichada'));
UPDATE salsas SET incluida=FALSE WHERE lower(nombre) IN ('acevichada','asevichada');

DO $$
DECLARE salsa RECORD; categoria BIGINT; producto BIGINT; precio_extra NUMERIC;
BEGIN
 SELECT id_categoria INTO categoria FROM categorias WHERE nombre_categoria='Salsas extras';
 FOR salsa IN SELECT * FROM salsas WHERE id_producto_extra IS NULL LOOP
   precio_extra := CASE WHEN lower(salsa.nombre) IN ('soya','agridulce','teriyaki') THEN 500
                        WHEN lower(salsa.nombre) IN ('acevichada','asevichada') THEN 650 ELSE 0 END;
   INSERT INTO productos(id_categoria,nombre_producto,descripcion,precio,disponible)
   VALUES(categoria,'Salsa extra · ' || salsa.nombre,'Porción adicional de ' || salsa.nombre,
          precio_extra,salsa.activa AND precio_extra>0)
   ON CONFLICT(id_categoria,nombre_producto) DO UPDATE SET nombre_producto=EXCLUDED.nombre_producto
   RETURNING id_producto INTO producto;
   UPDATE salsas SET id_producto_extra=producto WHERE id_salsa=salsa.id_salsa;
 END LOOP;
END $$;

-- El artículo genérico anterior se conserva para el historial, pero ya no se vende sin elegir salsa.
UPDATE productos SET disponible=FALSE WHERE nombre_producto='Salsa extra' AND NOT requiere_configuracion;

INSERT INTO schema_migrations(id) VALUES('028_extra_sauces');
