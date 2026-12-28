using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System.Reflection;

namespace KameronSushi.Infrastructure;

public static class DatabaseMigrations
{
    public static async Task ApplyKameronSushiMigrationsAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await EnsureInitialSchemaAsync(connection, cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var setupCommand = connection.CreateCommand())
        {
            setupCommand.Transaction = transaction;
            setupCommand.CommandText = """
                SELECT pg_advisory_xact_lock(hashtext('kameron_sushi_schema_migrations'));
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    id VARCHAR(100) PRIMARY KEY,
                    aplicado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                """;
            await setupCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "002_edenred_payment_method", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE pagos DROP CONSTRAINT IF EXISTS ck_pago_metodo;
                ALTER TABLE pagos ADD CONSTRAINT ck_pago_metodo
                    CHECK (metodo IN ('efectivo', 'transferencia', 'tarjeta', 'edenred'));
                INSERT INTO schema_migrations (id) VALUES ('002_edenred_payment_method');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "003_cash_shift_accounting", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE turnos ADD COLUMN IF NOT EXISTS monto_inicial NUMERIC(12,0) NOT NULL DEFAULT 0;
                ALTER TABLE turnos ADD COLUMN IF NOT EXISTS efectivo_contado NUMERIC(12,0);
                ALTER TABLE turnos ADD COLUMN IF NOT EXISTS efectivo_esperado NUMERIC(12,0);
                ALTER TABLE turnos ADD COLUMN IF NOT EXISTS diferencia_efectivo NUMERIC(12,0);

                CREATE TABLE IF NOT EXISTS movimientos_caja (
                    id_movimiento BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    id_turno BIGINT NOT NULL REFERENCES turnos(id_turno) ON DELETE RESTRICT,
                    tipo VARCHAR(20) NOT NULL,
                    monto NUMERIC(12,0) NOT NULL,
                    motivo VARCHAR(250) NOT NULL,
                    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    CONSTRAINT ck_movimiento_caja_tipo CHECK (tipo IN ('ingreso', 'retiro', 'gasto')),
                    CONSTRAINT ck_movimiento_caja_monto CHECK (monto > 0),
                    CONSTRAINT ck_movimiento_caja_motivo CHECK (btrim(motivo) <> '')
                );
                CREATE INDEX IF NOT EXISTS ix_movimientos_caja_turno
                    ON movimientos_caja (id_turno, creado_en);
                INSERT INTO schema_migrations (id) VALUES ('003_cash_shift_accounting');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "004_admin_catalog", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE productos ADD COLUMN IF NOT EXISTS orden INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE producto_envolturas ADD COLUMN IF NOT EXISTS activa BOOLEAN NOT NULL DEFAULT TRUE;
                INSERT INTO schema_migrations (id) VALUES ('004_admin_catalog');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "005_promotions", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand(); migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                CREATE TABLE IF NOT EXISTS promociones_admin (
                    id_promocion BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    id_producto BIGINT NOT NULL UNIQUE REFERENCES productos(id_producto) ON DELETE RESTRICT,
                    productos_incluidos TEXT,
                    salsas_incluidas INTEGER NOT NULL DEFAULT 0 CHECK (salsas_incluidas >= 0),
                    vigente_desde TIMESTAMPTZ,
                    vigente_hasta TIMESTAMPTZ,
                    habilitada_retiro BOOLEAN NOT NULL DEFAULT TRUE,
                    habilitada_delivery BOOLEAN NOT NULL DEFAULT TRUE,
                    activa BOOLEAN NOT NULL DEFAULT TRUE,
                    actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    CONSTRAINT ck_promocion_vigencia CHECK (vigente_hasta IS NULL OR vigente_desde IS NULL OR vigente_hasta > vigente_desde),
                    CONSTRAINT ck_promocion_canal CHECK (habilitada_retiro OR habilitada_delivery)
                );
                INSERT INTO schema_migrations (id) VALUES ('005_promotions');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "006_admin_kitchen_settings", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand(); migrationCommand.Transaction = transaction; migrationCommand.CommandText = """
                CREATE TABLE IF NOT EXISTS configuracion_operativa (
                    clave VARCHAR(100) PRIMARY KEY,
                    valor VARCHAR(500) NOT NULL,
                    actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                INSERT INTO configuracion_operativa(clave,valor) VALUES('tiempo_objetivo_cocina_minutos','20') ON CONFLICT(clave) DO NOTHING;
                INSERT INTO schema_migrations(id) VALUES('006_admin_kitchen_settings');
                """; await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "007_kitchen_print_queue", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS pendiente_impresion BOOLEAN NOT NULL DEFAULT FALSE;
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS impreso_en TIMESTAMPTZ;
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS impreso_por VARCHAR(150);
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS impresion_token UUID;
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS impresion_tomada_en TIMESTAMPTZ;
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS impresion_tomada_por VARCHAR(150);
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS impresion_reintentar_en TIMESTAMPTZ NOT NULL DEFAULT NOW();
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS intentos_impresion INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS ultimo_error_impresion VARCHAR(500);

                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM pg_constraint
                         WHERE conname = 'ck_pedido_intentos_impresion'
                           AND conrelid = 'pedidos'::regclass
                    ) THEN
                        ALTER TABLE pedidos ADD CONSTRAINT ck_pedido_intentos_impresion
                            CHECK (intentos_impresion >= 0);
                    END IF;
                END;
                $$;

                CREATE INDEX IF NOT EXISTS ix_pedidos_impresion_pendiente
                    ON pedidos (impresion_reintentar_en, creado_en)
                    WHERE pendiente_impresion = TRUE AND impreso_en IS NULL;

                CREATE OR REPLACE FUNCTION encolar_impresion_pedido()
                RETURNS TRIGGER
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW.estado = 'cancelado' THEN
                        NEW.pendiente_impresion := FALSE;
                        NEW.impresion_token := NULL;
                        NEW.impresion_tomada_en := NULL;
                        NEW.impresion_tomada_por := NULL;
                    ELSIF TG_OP = 'INSERT' THEN
                        IF NEW.estado IN ('confirmado', 'en_preparacion') AND NEW.impreso_en IS NULL THEN
                            NEW.pendiente_impresion := TRUE;
                            NEW.impresion_reintentar_en := NOW();
                        END IF;
                    ELSIF NEW.estado IN ('confirmado', 'en_preparacion')
                          AND OLD.estado IS DISTINCT FROM NEW.estado
                          AND NEW.impreso_en IS NULL THEN
                        NEW.pendiente_impresion := TRUE;
                        NEW.impresion_reintentar_en := NOW();
                    END IF;
                    RETURN NEW;
                END;
                $$;

                DROP TRIGGER IF EXISTS trg_pedidos_encolar_impresion ON pedidos;
                CREATE TRIGGER trg_pedidos_encolar_impresion
                    BEFORE INSERT OR UPDATE OF estado ON pedidos
                    FOR EACH ROW EXECUTE FUNCTION encolar_impresion_pedido();

                INSERT INTO schema_migrations(id) VALUES('007_kitchen_print_queue');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "008_authentication", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                INSERT INTO roles(codigo,nombre,descripcion) VALUES
                    ('administrador','Administrador','Acceso completo a la administración'),
                    ('caja','Caja','Ingreso de pedidos y cobros'),
                    ('cocina','Cocina','Preparación y cambio de estado de pedidos')
                ON CONFLICT(codigo) DO UPDATE SET nombre=EXCLUDED.nombre,descripcion=EXCLUDED.descripcion;
                DELETE FROM roles r WHERE r.codigo='repartidor'
                  AND NOT EXISTS(SELECT 1 FROM usuario_roles ur WHERE ur.id_rol=r.id_rol);

                CREATE TABLE IF NOT EXISTS sesiones_usuario (
                    id_sesion BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    id_usuario BIGINT NOT NULL REFERENCES usuarios(id_usuario) ON DELETE CASCADE,
                    token_hash CHAR(64) NOT NULL UNIQUE,
                    dispositivo VARCHAR(150),
                    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    expira_en TIMESTAMPTZ NOT NULL,
                    revocada_en TIMESTAMPTZ,
                    CONSTRAINT ck_sesion_expiracion CHECK (expira_en > creado_en)
                );
                CREATE INDEX IF NOT EXISTS ix_sesiones_usuario_vigente
                    ON sesiones_usuario(token_hash,expira_en) WHERE revocada_en IS NULL;

                UPDATE pedidos SET estado='listo',listo_en=COALESCE(listo_en,actualizado_en)
                 WHERE estado IN ('en_reparto','entregado');
                ALTER TABLE pedidos DROP CONSTRAINT IF EXISTS ck_pedido_estado;
                ALTER TABLE pedidos ADD CONSTRAINT ck_pedido_estado CHECK (estado IN (
                    'borrador','pendiente_pago','confirmado','en_preparacion','listo','cancelado'));

                INSERT INTO schema_migrations(id) VALUES('008_authentication');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "009_order_lifecycle", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                CREATE TABLE IF NOT EXISTS historial_estados_pedido (
                    id_cambio BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    id_pedido BIGINT NOT NULL REFERENCES pedidos(id_pedido) ON DELETE RESTRICT,
                    estado_anterior VARCHAR(30),
                    estado_nuevo VARCHAR(30) NOT NULL,
                    motivo VARCHAR(500),
                    origen VARCHAR(30) NOT NULL DEFAULT 'sistema',
                    id_usuario BIGINT REFERENCES usuarios(id_usuario) ON DELETE SET NULL,
                    cambiado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS ix_historial_estados_pedido
                    ON historial_estados_pedido(id_pedido,cambiado_en,id_cambio);

                CREATE OR REPLACE FUNCTION validar_transicion_estado_pedido()
                RETURNS TRIGGER LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.estado = OLD.estado THEN RETURN NEW; END IF;
                    IF NOT (
                        (OLD.estado='borrador' AND NEW.estado IN ('pendiente_pago','confirmado','cancelado')) OR
                        (OLD.estado='pendiente_pago' AND NEW.estado IN ('confirmado','cancelado')) OR
                        (OLD.estado='confirmado' AND NEW.estado IN ('en_preparacion','cancelado')) OR
                        (OLD.estado='en_preparacion' AND NEW.estado IN ('listo','cancelado'))
                    ) THEN
                        RAISE EXCEPTION 'Transición de pedido no permitida: % -> %', OLD.estado, NEW.estado;
                    END IF;
                    IF NEW.estado='listo' THEN NEW.listo_en := COALESCE(NEW.listo_en,NOW()); END IF;
                    RETURN NEW;
                END; $$;
                DROP TRIGGER IF EXISTS trg_pedidos_validar_transicion ON pedidos;
                CREATE TRIGGER trg_pedidos_validar_transicion
                    BEFORE UPDATE OF estado ON pedidos FOR EACH ROW
                    EXECUTE FUNCTION validar_transicion_estado_pedido();

                CREATE OR REPLACE FUNCTION auditar_estado_pedido()
                RETURNS TRIGGER LANGUAGE plpgsql AS $$
                DECLARE
                    v_usuario TEXT := current_setting('kameron.usuario_id', TRUE);
                    v_motivo TEXT := current_setting('kameron.motivo', TRUE);
                    v_origen TEXT := current_setting('kameron.origen', TRUE);
                BEGIN
                    IF TG_OP='INSERT' THEN
                        INSERT INTO historial_estados_pedido(id_pedido,estado_anterior,estado_nuevo,motivo,origen,id_usuario)
                        VALUES(NEW.id_pedido,NULL,NEW.estado,NULL,COALESCE(NULLIF(v_origen,''),'sistema'),NULLIF(v_usuario,'')::BIGINT);
                    ELSIF NEW.estado IS DISTINCT FROM OLD.estado THEN
                        INSERT INTO historial_estados_pedido(id_pedido,estado_anterior,estado_nuevo,motivo,origen,id_usuario)
                        VALUES(NEW.id_pedido,OLD.estado,NEW.estado,NULLIF(v_motivo,''),COALESCE(NULLIF(v_origen,''),'sistema'),NULLIF(v_usuario,'')::BIGINT);
                    END IF;
                    RETURN NEW;
                END; $$;
                DROP TRIGGER IF EXISTS trg_pedidos_auditar_estado ON pedidos;
                CREATE TRIGGER trg_pedidos_auditar_estado
                    AFTER INSERT OR UPDATE OF estado ON pedidos FOR EACH ROW
                    EXECUTE FUNCTION auditar_estado_pedido();

                INSERT INTO historial_estados_pedido(id_pedido,estado_anterior,estado_nuevo,motivo,origen,cambiado_en)
                SELECT p.id_pedido,NULL,p.estado,'Estado existente al habilitar el historial','migracion',p.creado_en
                  FROM pedidos p
                 WHERE NOT EXISTS(SELECT 1 FROM historial_estados_pedido h WHERE h.id_pedido=p.id_pedido);
                INSERT INTO schema_migrations(id) VALUES('009_order_lifecycle');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "010_direct_kitchen_preparation", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                SELECT set_config('kameron.origen','migracion',true),
                       set_config('kameron.motivo','Ingreso directo a preparación',true);
                UPDATE pedidos SET estado='en_preparacion' WHERE estado='confirmado';

                CREATE OR REPLACE FUNCTION validar_transicion_estado_pedido()
                RETURNS TRIGGER LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.estado = OLD.estado THEN RETURN NEW; END IF;
                    IF NOT (
                        (OLD.estado='borrador' AND NEW.estado IN ('pendiente_pago','en_preparacion','cancelado')) OR
                        (OLD.estado='pendiente_pago' AND NEW.estado IN ('en_preparacion','cancelado')) OR
                        (OLD.estado='confirmado' AND NEW.estado IN ('en_preparacion','cancelado')) OR
                        (OLD.estado='en_preparacion' AND NEW.estado IN ('listo','cancelado'))
                    ) THEN
                        RAISE EXCEPTION 'Transición de pedido no permitida: % -> %', OLD.estado, NEW.estado;
                    END IF;
                    IF NEW.estado='listo' THEN NEW.listo_en := COALESCE(NEW.listo_en,NOW()); END IF;
                    RETURN NEW;
                END; $$;

                CREATE OR REPLACE FUNCTION encolar_impresion_pedido()
                RETURNS TRIGGER LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.estado = 'cancelado' THEN
                        NEW.pendiente_impresion := FALSE;
                        NEW.impresion_token := NULL;
                        NEW.impresion_tomada_en := NULL;
                        NEW.impresion_tomada_por := NULL;
                    ELSIF TG_OP = 'INSERT' THEN
                        IF NEW.estado = 'en_preparacion' AND NEW.impreso_en IS NULL THEN
                            NEW.pendiente_impresion := TRUE;
                            NEW.impresion_reintentar_en := NOW();
                        END IF;
                    ELSIF NEW.estado = 'en_preparacion'
                          AND OLD.estado IS DISTINCT FROM NEW.estado
                          AND NEW.impreso_en IS NULL THEN
                        NEW.pendiente_impresion := TRUE;
                        NEW.impresion_reintentar_en := NOW();
                    END IF;
                    RETURN NEW;
                END; $$;

                INSERT INTO schema_migrations(id) VALUES('010_direct_kitchen_preparation');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "011_offline_order_idempotency", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS id_operacion_cliente UUID;
                CREATE UNIQUE INDEX IF NOT EXISTS ux_pedidos_operacion_cliente
                    ON pedidos(id_operacion_cliente)
                    WHERE id_operacion_cliente IS NOT NULL;
                INSERT INTO schema_migrations(id) VALUES('011_offline_order_idempotency');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "012_monthly_archives", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                CREATE TABLE IF NOT EXISTS archivos_mensuales (
                    periodo_inicio DATE PRIMARY KEY,
                    periodo_fin DATE NOT NULL,
                    sha256 CHAR(64) NOT NULL,
                    tamano_bytes BIGINT NOT NULL CHECK(tamano_bytes>=0),
                    preparado_en TIMESTAMPTZ NOT NULL,
                    confirmado_en TIMESTAMPTZ,
                    confirmado_por BIGINT REFERENCES usuarios(id_usuario) ON DELETE SET NULL,
                    purgado_en TIMESTAMPTZ,
                    CONSTRAINT ck_archivo_periodo CHECK(periodo_fin=periodo_inicio+INTERVAL '1 month')
                );
                CREATE INDEX IF NOT EXISTS ix_pedidos_archivo_creado ON pedidos(creado_en);
                CREATE INDEX IF NOT EXISTS ix_mensajes_archivo_creado ON mensajes_whatsapp(creado_en);
                CREATE INDEX IF NOT EXISTS ix_turnos_archivo_cerrado ON turnos(cerrado_en) WHERE cerrado_en IS NOT NULL;
                INSERT INTO schema_migrations(id) VALUES('012_monthly_archives');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "013_archive_retention_policy", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE archivos_mensuales
                    ADD COLUMN IF NOT EXISTS version_esquema INTEGER NOT NULL DEFAULT 1,
                    ADD COLUMN IF NOT EXISTS mensajes_purgados_en TIMESTAMPTZ;
                UPDATE archivos_mensuales
                   SET confirmado_en=NULL, confirmado_por=NULL
                 WHERE version_esquema<2 AND purgado_en IS NULL;
                CREATE INDEX IF NOT EXISTS ix_eventos_pagos_archivo_recibido
                    ON eventos_pagos(recibido_en) WHERE id_pago IS NULL;
                INSERT INTO schema_migrations(id) VALUES('013_archive_retention_policy');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "014_customer_mobile_accounts", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                CREATE TABLE IF NOT EXISTS cuentas_cliente_app (
                    id_cuenta_app BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    id_cliente BIGINT NOT NULL UNIQUE REFERENCES clientes(id_cliente) ON DELETE CASCADE,
                    telefono_normalizado VARCHAR(20) NOT NULL UNIQUE,
                    pin_hash VARCHAR(255) NOT NULL,
                    estado VARCHAR(20) NOT NULL DEFAULT 'activa' CHECK(estado IN ('activa','bloqueada','cerrada')),
                    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE TABLE IF NOT EXISTS sesiones_cliente_app (
                    id_sesion BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    id_cuenta_app BIGINT NOT NULL REFERENCES cuentas_cliente_app(id_cuenta_app) ON DELETE CASCADE,
                    token_hash CHAR(64) NOT NULL UNIQUE,
                    dispositivo VARCHAR(150),
                    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    expira_en TIMESTAMPTZ NOT NULL,
                    revocada_en TIMESTAMPTZ,
                    CHECK(expira_en>creado_en)
                );
                CREATE INDEX IF NOT EXISTS ix_sesiones_cliente_app_vigente
                    ON sesiones_cliente_app(token_hash,expira_en) WHERE revocada_en IS NULL;
                INSERT INTO reglas_fidelizacion(nombre,monto_por_punto,compra_minima)
                SELECT 'Regla general',1000,1000
                 WHERE NOT EXISTS(SELECT 1 FROM reglas_fidelizacion WHERE activa AND vigente_desde<=NOW() AND (vigente_hasta IS NULL OR vigente_hasta>NOW()));
                INSERT INTO schema_migrations(id) VALUES('014_customer_mobile_accounts');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "015_google_customer_auth", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE cuentas_cliente_app ALTER COLUMN pin_hash DROP NOT NULL;
                ALTER TABLE cuentas_cliente_app ADD COLUMN IF NOT EXISTS google_subject VARCHAR(100);
                CREATE UNIQUE INDEX IF NOT EXISTS ux_cuentas_cliente_app_google
                    ON cuentas_cliente_app(google_subject) WHERE google_subject IS NOT NULL;
                ALTER TABLE cuentas_cliente_app DROP CONSTRAINT IF EXISTS ck_cuenta_cliente_autenticacion;
                ALTER TABLE cuentas_cliente_app ADD CONSTRAINT ck_cuenta_cliente_autenticacion
                    CHECK(pin_hash IS NOT NULL OR google_subject IS NOT NULL);
                INSERT INTO schema_migrations(id) VALUES('015_google_customer_auth');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "016_product_images", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE productos ADD COLUMN IF NOT EXISTS imagen_url TEXT;
                INSERT INTO schema_migrations(id) VALUES('016_product_images');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "017_mobile_notifications_and_delivery", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                CREATE TABLE IF NOT EXISTS dispositivos_notificacion_cliente (
                    id_dispositivo BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    id_cliente BIGINT NOT NULL REFERENCES clientes(id_cliente) ON DELETE CASCADE,
                    token_fcm VARCHAR(4096) NOT NULL UNIQUE,
                    plataforma VARCHAR(20) NOT NULL CHECK(plataforma IN ('android')),
                    nombre_dispositivo VARCHAR(150),
                    activo BOOLEAN NOT NULL DEFAULT TRUE,
                    registrado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    ultimo_uso_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                CREATE INDEX IF NOT EXISTS ix_dispositivos_notificacion_cliente_activos
                    ON dispositivos_notificacion_cliente(id_cliente,ultimo_uso_en DESC)
                    WHERE activo=TRUE;

                ALTER TABLE pedidos DROP CONSTRAINT IF EXISTS ck_pedido_estado;
                ALTER TABLE pedidos ADD CONSTRAINT ck_pedido_estado CHECK (estado IN (
                    'borrador','pendiente_pago','confirmado','en_preparacion','listo','en_reparto','cancelado'));

                CREATE OR REPLACE FUNCTION validar_transicion_estado_pedido()
                RETURNS TRIGGER LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.estado = OLD.estado THEN RETURN NEW; END IF;
                    IF NOT (
                        (OLD.estado='borrador' AND NEW.estado IN ('pendiente_pago','en_preparacion','cancelado')) OR
                        (OLD.estado='pendiente_pago' AND NEW.estado IN ('en_preparacion','cancelado')) OR
                        (OLD.estado='confirmado' AND NEW.estado IN ('en_preparacion','cancelado')) OR
                        (OLD.estado='en_preparacion' AND NEW.estado IN ('listo','cancelado')) OR
                        (OLD.estado='listo' AND NEW.estado='en_reparto' AND NEW.tipo_entrega='delivery')
                    ) THEN
                        RAISE EXCEPTION 'Transición de pedido no permitida: % -> %', OLD.estado, NEW.estado;
                    END IF;
                    IF NEW.estado='listo' THEN NEW.listo_en := COALESCE(NEW.listo_en,NOW()); END IF;
                    RETURN NEW;
                END; $$;

                INSERT INTO schema_migrations(id) VALUES('017_mobile_notifications_and_delivery');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "018_product_offer_prices", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE promociones_admin
                    ADD COLUMN IF NOT EXISTS precio_oferta NUMERIC(12,2);
                ALTER TABLE promociones_admin
                    DROP CONSTRAINT IF EXISTS ck_promocion_precio_oferta;
                ALTER TABLE promociones_admin
                    ADD CONSTRAINT ck_promocion_precio_oferta
                    CHECK (precio_oferta IS NULL OR precio_oferta > 0);
                INSERT INTO schema_migrations(id) VALUES('018_product_offer_prices');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "019_advertising_panels", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                CREATE TABLE IF NOT EXISTS paneles_publicidad (
                    id_panel BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    titulo VARCHAR(120) NOT NULL,
                    descripcion VARCHAR(300),
                    imagen_url TEXT,
                    duracion_segundos INTEGER NOT NULL DEFAULT 8,
                    orden INTEGER NOT NULL DEFAULT 0,
                    activa BOOLEAN NOT NULL DEFAULT TRUE,
                    creado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    CONSTRAINT ck_panel_publicidad_titulo CHECK (BTRIM(titulo) <> ''),
                    CONSTRAINT ck_panel_publicidad_duracion CHECK (duracion_segundos BETWEEN 3 AND 120),
                    CONSTRAINT ck_panel_publicidad_orden CHECK (orden >= 0)
                );
                CREATE INDEX IF NOT EXISTS ix_paneles_publicidad_reproduccion
                    ON paneles_publicidad(activa, orden, id_panel);
                INSERT INTO schema_migrations(id) VALUES('019_advertising_panels');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "020_optional_order_contact_phone", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS telefono_contacto VARCHAR(20);
                ALTER TABLE pedidos DROP CONSTRAINT IF EXISTS ck_pedido_telefono_contacto;
                ALTER TABLE pedidos ADD CONSTRAINT ck_pedido_telefono_contacto
                    CHECK (telefono_contacto IS NULL OR BTRIM(telefono_contacto) <> '');
                INSERT INTO schema_migrations(id) VALUES('020_optional_order_contact_phone');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "021_test_data_markers", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE turnos ADD COLUMN IF NOT EXISTS es_prueba BOOLEAN NOT NULL DEFAULT FALSE;
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS es_prueba BOOLEAN NOT NULL DEFAULT FALSE;
                UPDATE pedidos p
                   SET es_prueba = t.es_prueba
                  FROM turnos t
                 WHERE p.id_turno = t.id_turno
                   AND p.es_prueba IS DISTINCT FROM t.es_prueba;
                CREATE INDEX IF NOT EXISTS ix_turnos_prueba_abierto
                    ON turnos(es_prueba, abierto_en DESC);
                CREATE INDEX IF NOT EXISTS ix_pedidos_prueba_creado
                    ON pedidos(es_prueba, creado_en DESC);
                INSERT INTO schema_migrations(id) VALUES('021_test_data_markers');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "022_shift_order_numbers", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE pedidos ADD COLUMN IF NOT EXISTS numero_turno INTEGER;
                WITH numerados AS (
                    SELECT id_pedido,
                           ROW_NUMBER() OVER (PARTITION BY id_turno ORDER BY creado_en, id_pedido)::INTEGER AS numero
                      FROM pedidos
                     WHERE id_turno IS NOT NULL
                )
                UPDATE pedidos p
                   SET numero_turno = n.numero
                  FROM numerados n
                 WHERE p.id_pedido = n.id_pedido
                   AND p.numero_turno IS NULL;
                ALTER TABLE pedidos DROP CONSTRAINT IF EXISTS ck_pedido_numero_turno;
                ALTER TABLE pedidos ADD CONSTRAINT ck_pedido_numero_turno
                    CHECK (numero_turno IS NULL OR numero_turno > 0);
                CREATE UNIQUE INDEX IF NOT EXISTS uq_pedido_numero_por_turno
                    ON pedidos(id_turno, numero_turno)
                    WHERE id_turno IS NOT NULL AND numero_turno IS NOT NULL;
                CREATE OR REPLACE FUNCTION asignar_numero_pedido_turno()
                RETURNS TRIGGER AS $$
                BEGIN
                    IF NEW.id_turno IS NOT NULL AND NEW.numero_turno IS NULL THEN
                        PERFORM pg_advisory_xact_lock(NEW.id_turno);
                        SELECT COALESCE(MAX(numero_turno), 0) + 1
                          INTO NEW.numero_turno
                          FROM pedidos
                         WHERE id_turno = NEW.id_turno;
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;
                DROP TRIGGER IF EXISTS trg_asignar_numero_pedido_turno ON pedidos;
                CREATE TRIGGER trg_asignar_numero_pedido_turno
                    BEFORE INSERT OR UPDATE OF id_turno ON pedidos
                    FOR EACH ROW EXECUTE FUNCTION asignar_numero_pedido_turno();
                INSERT INTO schema_migrations(id) VALUES('022_shift_order_numbers');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "023_roll_promotion_configuration", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE productos ADD COLUMN IF NOT EXISTS cantidad_rolls_promocion INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE productos ADD COLUMN IF NOT EXISTS cantidad_salsas_promocion INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE productos DROP CONSTRAINT IF EXISTS ck_producto_promocion_rolls;
                ALTER TABLE productos ADD CONSTRAINT ck_producto_promocion_rolls CHECK (cantidad_rolls_promocion BETWEEN 0 AND 20);
                ALTER TABLE productos DROP CONSTRAINT IF EXISTS ck_producto_promocion_salsas;
                ALTER TABLE productos ADD CONSTRAINT ck_producto_promocion_salsas CHECK (cantidad_salsas_promocion BETWEEN 0 AND 20);
                UPDATE productos SET cantidad_rolls_promocion=4,cantidad_salsas_promocion=2 WHERE nombre_producto='Promoción 40 cortes';
                UPDATE productos SET cantidad_rolls_promocion=5,cantidad_salsas_promocion=3 WHERE nombre_producto='Promoción 50 cortes';
                UPDATE productos SET cantidad_rolls_promocion=6,cantidad_salsas_promocion=4 WHERE nombre_producto='Promoción 60 cortes';
                UPDATE productos SET cantidad_rolls_promocion=7,cantidad_salsas_promocion=5 WHERE nombre_producto='Promoción 70 cortes';
                UPDATE productos SET cantidad_rolls_promocion=8,cantidad_salsas_promocion=6 WHERE nombre_producto='Promoción 80 cortes';
                INSERT INTO schema_migrations(id) VALUES('023_roll_promotion_configuration');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "024_shift_estimated_wait", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                ALTER TABLE turnos ADD COLUMN IF NOT EXISTS espera_minima_minutos INTEGER;
                ALTER TABLE turnos ADD COLUMN IF NOT EXISTS espera_maxima_minutos INTEGER;
                ALTER TABLE turnos DROP CONSTRAINT IF EXISTS ck_turno_tiempo_espera;
                ALTER TABLE turnos ADD CONSTRAINT ck_turno_tiempo_espera CHECK (
                    (espera_minima_minutos IS NULL AND espera_maxima_minutos IS NULL)
                    OR
                    (espera_minima_minutos BETWEEN 5 AND 240
                     AND espera_maxima_minutos BETWEEN 5 AND 240
                     AND espera_minima_minutos <= espera_maxima_minutos)
                );
                INSERT INTO schema_migrations(id) VALUES('024_shift_estimated_wait');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "025_handroll_panko", cancellationToken))
        {
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = """
                UPDATE producto_envolturas pe SET predeterminada=FALSE
                  FROM productos p,categorias c
                 WHERE pe.id_producto=p.id_producto AND c.id_categoria=p.id_categoria
                   AND LOWER(c.nombre_categoria)='hand rolls';
                INSERT INTO producto_envolturas (id_producto,id_envoltura,precio_adicional,predeterminada,activa)
                SELECT p.id_producto,e.id_envoltura,0,TRUE,TRUE
                  FROM productos p JOIN categorias c ON c.id_categoria=p.id_categoria
                  CROSS JOIN envolturas e
                 WHERE LOWER(c.nombre_categoria)='hand rolls' AND LOWER(e.nombre)='panko'
                ON CONFLICT (id_producto,id_envoltura) DO UPDATE
                    SET precio_adicional=0,predeterminada=TRUE,activa=TRUE;
                UPDATE producto_envolturas pe SET activa=FALSE,predeterminada=FALSE
                  FROM productos p,categorias c,envolturas e
                 WHERE pe.id_producto=p.id_producto AND c.id_categoria=p.id_categoria
                   AND e.id_envoltura=pe.id_envoltura
                   AND LOWER(c.nombre_categoria)='hand rolls' AND LOWER(e.nombre)<>'panko';
                UPDATE opciones_roll o SET id_producto_envoltura_fija=pe.id_producto_envoltura
                  FROM productos p,categorias c,producto_envolturas pe,envolturas e
                 WHERE o.id_producto=p.id_producto AND c.id_categoria=p.id_categoria
                   AND pe.id_producto=p.id_producto AND e.id_envoltura=pe.id_envoltura
                   AND LOWER(c.nombre_categoria)='hand rolls' AND LOWER(e.nombre)='panko';
                INSERT INTO schema_migrations(id) VALUES('025_handroll_panko');
                """;
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "026_delivery_dispatch_completion", cancellationToken))
        {
            await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
                "KameronSushi.Infrastructure.Database.026_delivery_dispatch_completion.sql")
                ?? throw new InvalidOperationException("No se encontró la migración de cierre de delivery.");
            using var reader = new StreamReader(stream);
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = await reader.ReadToEndAsync(cancellationToken);
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "027_checkout_reservations", cancellationToken))
        {
            await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
                "KameronSushi.Infrastructure.Database.027_checkout_reservations.sql")
                ?? throw new InvalidOperationException("No se encontró la migración 027.");
            using var reader = new StreamReader(stream);
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = await reader.ReadToEndAsync(cancellationToken);
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "028_extra_sauces", cancellationToken))
        {
            await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
                "KameronSushi.Infrastructure.Database.028_extra_sauces.sql")
                ?? throw new InvalidOperationException("No se encontró la migración 028.");
            using var reader = new StreamReader(stream);
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = await reader.ReadToEndAsync(cancellationToken);
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "029_ordering_hours", cancellationToken))
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                CREATE TABLE configuracion_recepcion (
                    id SMALLINT PRIMARY KEY CHECK(id=1), horario JSONB NOT NULL,
                    turno_control BIGINT, pausado BOOLEAN NOT NULL DEFAULT FALSE,
                    extendido_hasta TIMESTAMPTZ, actualizado_en TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                INSERT INTO configuracion_recepcion(id,horario) VALUES(1,@schedule);
                INSERT INTO schema_migrations(id) VALUES('029_ordering_hours');
                """;
            command.Parameters.AddWithValue("schedule", NpgsqlTypes.NpgsqlDbType.Jsonb,
                System.Text.Json.JsonSerializer.Serialize(KameronSushi.Application.Ordering.OrderingPolicy.Default,
                    new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "030_payment_refunds", cancellationToken))
        {
            await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
                "KameronSushi.Infrastructure.Database.030_payment_refunds.sql")
                ?? throw new InvalidOperationException("No se encontró la migración 030.");
            using var reader = new StreamReader(stream);
            await using var migrationCommand = connection.CreateCommand();
            migrationCommand.Transaction = transaction;
            migrationCommand.CommandText = await reader.ReadToEndAsync(cancellationToken);
            await migrationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!await IsAppliedAsync(connection, transaction, "031_preparation_requests", cancellationToken))
        {
            await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
                "KameronSushi.Infrastructure.Database.031_preparation_requests.sql")
                ?? throw new InvalidOperationException("No se encontró la migración 031.");
            using var reader = new StreamReader(stream);
            await using var migration = new NpgsqlCommand(await reader.ReadToEndAsync(cancellationToken), connection, transaction);
            await migration.ExecuteNonQueryAsync(cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, "032_beverage_options", cancellationToken))
        {
            await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
                "KameronSushi.Infrastructure.Database.032_beverage_options.sql")
                ?? throw new InvalidOperationException("No se encontró la migración 032.");
            using var reader = new StreamReader(stream);
            await using var migration = new NpgsqlCommand(await reader.ReadToEndAsync(cancellationToken), connection, transaction);
            await migration.ExecuteNonQueryAsync(cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, "033_order_contact_name", cancellationToken))
        {
            await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
                "KameronSushi.Infrastructure.Database.033_order_contact_name.sql")
                ?? throw new InvalidOperationException("No se encontró la migración 033.");
            using var reader = new StreamReader(stream);
            await using var migration = new NpgsqlCommand(await reader.ReadToEndAsync(cancellationToken), connection, transaction);
            await migration.ExecuteNonQueryAsync(cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, "034_deferred_local_payments", cancellationToken))
        {
            await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
                "KameronSushi.Infrastructure.Database.034_deferred_local_payments.sql")
                ?? throw new InvalidOperationException("No se encontró la migración 034.");
            using var reader = new StreamReader(stream);
            await using var migration = new NpgsqlCommand(await reader.ReadToEndAsync(cancellationToken), connection, transaction);
            await migration.ExecuteNonQueryAsync(cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, "035_android_deferred_payments", cancellationToken))
        {
            await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
                "KameronSushi.Infrastructure.Database.035_android_deferred_payments.sql")
                ?? throw new InvalidOperationException("No se encontró la migración 035.");
            using var reader = new StreamReader(stream);
            await using var migration = new NpgsqlCommand(await reader.ReadToEndAsync(cancellationToken), connection, transaction);
            await migration.ExecuteNonQueryAsync(cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, "036_product_condiments", cancellationToken))
        {
            await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
                "KameronSushi.Infrastructure.Database.036_product_condiments.sql")
                ?? throw new InvalidOperationException("No se encontró la migración 036.");
            using var reader = new StreamReader(stream);
            await using var migration = new NpgsqlCommand(await reader.ReadToEndAsync(cancellationToken), connection, transaction);
            await migration.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task EnsureInitialSchemaAsync(
        NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        await using var lockCommand = connection.CreateCommand();
        lockCommand.CommandText = "SELECT pg_advisory_lock(hashtext('kameron_sushi_initial_schema'));";
        await lockCommand.ExecuteNonQueryAsync(cancellationToken);
        try
        {
            await using var existsCommand = connection.CreateCommand();
            existsCommand.CommandText = "SELECT to_regclass('public.schema_migrations') IS NOT NULL;";
            if (Convert.ToBoolean(await existsCommand.ExecuteScalarAsync(cancellationToken))) return;

            const string resourceName = "KameronSushi.Infrastructure.Database.KameronSushi.sql";
            await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"No se encontró el recurso {resourceName}.");
            using var reader = new StreamReader(stream);
            var sql = await reader.ReadToEndAsync(cancellationToken);
            await using var schemaCommand = connection.CreateCommand();
            schemaCommand.CommandText = sql;
            schemaCommand.CommandTimeout = 180;
            await schemaCommand.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            await using var unlockCommand = connection.CreateCommand();
            unlockCommand.CommandText = "SELECT pg_advisory_unlock(hashtext('kameron_sushi_initial_schema'));";
            await unlockCommand.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task<bool> IsAppliedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string id,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE id = @id);";
        command.Parameters.AddWithValue("id", id);
        return Convert.ToBoolean(await command.ExecuteScalarAsync(cancellationToken));
    }
}
