ALTER TABLE pedidos ADD COLUMN nombre_contacto VARCHAR(150);
INSERT INTO schema_migrations(id) VALUES('033_order_contact_name') ON CONFLICT(id) DO NOTHING;
