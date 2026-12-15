CREATE TABLE bebida_opciones (
    id_opcion_bebida BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    id_producto BIGINT NOT NULL REFERENCES productos(id_producto) ON DELETE CASCADE,
    nombre VARCHAR(80) NOT NULL CHECK (BTRIM(nombre)<>''),
    disponible BOOLEAN NOT NULL DEFAULT TRUE
);
CREATE UNIQUE INDEX ux_bebida_opcion_nombre ON bebida_opciones(id_producto,LOWER(BTRIM(nombre)));

INSERT INTO productos(id_categoria,nombre_producto,descripcion,precio,requiere_configuracion,activo,disponible)
SELECT c.id_categoria,'Bebida en lata','Elige Coca-Cola o Pepsi según disponibilidad.',1300,FALSE,TRUE,TRUE
FROM categorias c WHERE LOWER(c.nombre_categoria)='bebidas'
AND NOT EXISTS(SELECT 1 FROM productos p WHERE p.id_categoria=c.id_categoria AND LOWER(p.nombre_producto) IN ('bebida en lata','bebida lata'));

INSERT INTO bebida_opciones(id_producto,nombre)
SELECT p.id_producto,brand.nombre FROM productos p JOIN categorias c ON c.id_categoria=p.id_categoria
CROSS JOIN (VALUES('Coca-Cola'),('Pepsi')) brand(nombre)
WHERE LOWER(c.nombre_categoria)='bebidas' AND LOWER(p.nombre_producto) LIKE 'bebida %'
ON CONFLICT DO NOTHING;

INSERT INTO schema_migrations(id) VALUES('032_beverage_options') ON CONFLICT(id) DO NOTHING;
