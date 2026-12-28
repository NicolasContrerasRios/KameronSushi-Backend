# Kameron Sushi — Backend

Base de ASP.NET Core 10 con controladores y arquitectura limpia. Todos los proyectos usan `net10.0`.

## Estructura

```text
backend/
├── KameronSushi.Backend.slnx
├── global.json
└── src/
    ├── KameronSushi.Domain/
    │   ├── Entities/
    │   ├── ValueObjects/
    │   ├── Enums/
    │   └── Exceptions/
    ├── KameronSushi.Application/
    │   ├── Abstractions/
    │   ├── Features/
    │   └── Common/
    ├── KameronSushi.Infrastructure/
    │   ├── Persistence/
    │   ├── Services/
    │   └── Integrations/
    └── KameronSushi.Api/
        ├── Controllers/
        ├── Contracts/
        ├── Properties/
        └── Program.cs
```

Las carpetas vacías contienen `.gitkeep` para conservarlas en Git.

## Responsabilidades y dependencias

| Proyecto | Responsabilidad | Referencias a proyectos |
| --- | --- | --- |
| Domain | Entidades, objetos de valor y reglas de negocio; independiente de HTTP y persistencia. | Ninguna |
| Application | Casos de uso organizados por funcionalidad en `Features`; interfaces para acceso a datos y servicios externos en `Abstractions`. | Domain |
| Infrastructure | Implementaciones de las interfaces de Application, persistencia e integraciones externas. | Application |
| Api | Controladores HTTP, contratos de entrada/salida y composición de dependencias en `Program.cs`. | Application, Infrastructure |

Las dependencias apuntan hacia el núcleo. Application y Domain no deben referenciar Infrastructure ni Api. Los controladores delegarán las operaciones a Application; las implementaciones concretas se registrarán en el contenedor de inyección de dependencias desde la API. Infrastructure puede acceder a Domain mediante la referencia transitiva de Application.

La solución implementa persistencia PostgreSQL, caja, cocina, pedidos Android, notificaciones y pagos y autenticación de operadores mediante sesiones revocables. Las rutas se autorizan según los roles `administrador`, `caja` y `cocina`.

## Configuración local sin filtrar secretos

El host y el nombre de la base están en `appsettings.json` porque no son credenciales. El usuario, la contraseña y las credenciales de las integraciones vigentes se guardan con Secret Manager, fuera del repositorio.

Desde `backend/src/KameronSushi.Api`:

```powershell
dotnet user-secrets set "Database:Username" "USUARIO_DE_RENDER"
dotnet user-secrets set "Database:Password" "CONTRASEÑA_DE_RENDER"
dotnet user-secrets set "Auth:BootstrapKey" "UNA_CLAVE_ALEATORIA_LARGA"
```

Los valores no deben copiarse a `appsettings.json`, archivos `.http`, capturas ni commits. `.env` también está ignorado, pero Secret Manager es la opción usada por este proyecto para desarrollo. Puedes revisar únicamente los nombres configurados con `dotnet user-secrets list`; ese comando también imprime los valores, así que no compartas su salida.

En Render configura las mismas claves como variables de entorno, reemplazando `:` por `__`:

```text
Database__Username
Database__Password
Auth__BootstrapKey
```

Como alternativa recomendada en Render, configura una sola variable secreta con la URL interna completa de PostgreSQL:

```text
DATABASE_URL=postgresql://USUARIO:CONTRASEÑA@HOST_INTERNO:5432/NOMBRE_BASE
```

`DATABASE_URL` tiene prioridad sobre las variables `Database__*`. Debe guardarse únicamente en **Environment** y nunca en archivos o commits. Cuando la base está vacía, el backend crea automáticamente el esquema consolidado y carga el catálogo inicial antes de empezar a escuchar solicitudes.

`Auth__BootstrapKey` se utiliza únicamente para crear el primer administrador desde la pantalla inicial de la aplicación. Después de crearlo, el endpoint de configuración queda deshabilitado por la existencia del administrador y la variable puede eliminarse de Render. Las sesiones duran 12 horas por defecto; puede cambiarse con `Auth__SessionHours`.

Los PIN de cuatro dígitos se almacenan con PBKDF2-HMAC-SHA256, una sal aleatoria por usuario y 600.000 iteraciones. Nunca se guarda el PIN original. PostgreSQL conserva únicamente el hash SHA-256 de cada token de sesión. Bloquear, deshabilitar o cambiar el PIN de un usuario revoca sus sesiones. El endpoint de acceso limita los intentos para reducir ataques por fuerza bruta.

La URL pública proporcionada se descompuso en `Host`, `Port=5432`, `Name=bd_kameron_sushi` y `SslMode=Require`. Npgsql arma internamente la conexión; la contraseña no aparece en la URL versionada.

## Integraciones retiradas

El bot de WhatsApp (Meta y Twilio) fue retirado: ya no hay webhooks de mensajeria, servicios de conversacion ni dependencia del SDK Twilio. El boton de WhatsApp del escritorio abre un enlace directo y no depende del bot.

Las tablas y migraciones historicas se conservan para mantener respaldos y compatibilidad con datos existentes. No se eliminan registros de PostgreSQL. Las variables antiguas de WhatsApp/Twilio ya no son leidas por el backend y pueden retirarse del entorno de despliegue.

## Flujo disponible

- API de caja para cargar el catálogo desde PostgreSQL y crear pedidos locales con sus detalles y pagos.
- API de cocina para consultar pedidos activos y marcarlos como listos.
- Ciclo operativo controlado `en_preparacion → listo`; todo pedido aceptado entra directamente a preparación.
- Historial de estados con fecha, origen y usuario responsable; cancelación obligatoriamente motivada.
- API administrativa para crear productos simples, cambiar sus datos y configurar productos canjeables.
- Consulta de fidelización por teléfono y canje de puntos desde la caja.
- Turnos reales de caja: apertura, consulta, reanudación y cierre; los pedidos locales quedan asociados al turno abierto.

Los pedidos Android y de caja comparten validacion de catalogo, numeracion por turno y calculo de envio por zona. Mercado Pago dispone de su propia integracion y webhook firmado, independientes del bot retirado.

## Ejecutar

### Horarios de recepción de pedidos

Administración > Horarios y pedidos permite configurar apertura y cierre por día, días sin atención y minutos de corte anticipado. La zona es `America/Santiago`; un cierre menor que la apertura corresponde a la madrugada siguiente. El corte se valida en el backend dentro de la creación transaccional del pedido Android y no necesita mantener encendido el escritorio ni ejecutar un temporizador de cierre.

La migración `029_ordering_hours` crea `configuracion_recepcion`. Inicialmente el horario automático está desactivado y los días sin habilitar: configura los horarios reales y activa el control para aplicar el bloqueo. Un turno abierto sigue siendo necesario; un turno de la jornada anterior no habilita la recepción de la nueva jornada. El arqueo, las ventas manuales de caja y la preparación de pedidos aceptados conservan su funcionamiento.

`GET/PUT /api/admin/ordering` y `POST /api/admin/ordering/control` requieren administrador. El control admite `pause`, `resume` y `extend` (1–120 minutos, máximo dos horas después del cierre). Las excepciones pertenecen al turno actual; reanudar respeta el corte. `GET /api/pos/ordering-status` permite a caja consultar el estado.

Los reintentos idempotentes y la aprobación de pagos Mercado Pago de pedidos ya registrados se procesan aunque el horario haya terminado. El corte rechaza operaciones nuevas, sin rechazar por horario un pago ya iniciado. Los respaldos y turnos históricos no se modifican.

Desde la carpeta `backend`, con el SDK .NET 10.0.201 o una banda posterior de .NET 10:

```powershell
dotnet restore KameronSushi.Backend.slnx
dotnet build KameronSushi.Backend.slnx --no-restore
dotnet run --project src/KameronSushi.Api --launch-profile http
```

- Salud del proceso: `http://localhost:5102/health`. Incluye una consulta real a PostgreSQL y devuelve estado no saludable si faltan credenciales o la base no responde.
- Documento OpenAPI en Development: `http://localhost:5102/openapi/v1.json`. No incluye interfaz Swagger UI.
- Peticiones de ejemplo: `src/KameronSushi.Api/KameronSushi.Api.http`.

La aplicación de escritorio usa `https://kameronsushi-backend.onrender.com/`, configurado en su `appsettings.json`. Para trabajar con una API local se puede reemplazar temporalmente por `http://localhost:5102/` y ejecutar primero el backend:

```powershell
dotnet run --project ..\AplicacionEscritorio\KameronSushi.Desktop
```

La URL está en `AplicacionEscritorio/KameronSushi.Desktop/appsettings.json`. En otro equipo o en producción puede reemplazarse sin recompilar mediante la variable `KAMERONSUSHI_API_URL`. La aplicación de escritorio no recibe la contraseña de PostgreSQL; únicamente el backend la conoce.

Al iniciar, el backend registra y aplica sus migraciones pendientes en la tabla `schema_migrations`. La migración `002_edenred_payment_method` permite guardar pagos Edenred.

## API inicial de caja y cocina

El detalle de compras de un cliente está disponible en `GET /api/customer/orders/{orderId}` con su token de sesión. El identificador es `orderId` del historial, no el número visible por turno. Solo devuelve pedidos de esa cuenta e incluye productos, cantidades, selecciones guardadas, importes, canjes, envío y descuento. Un pedido no perteneciente responde404.

| Método | Ruta | Función |
| --- | --- | --- |
| `GET` | `/api/pos/catalog` | Devuelve productos activos y, para los rolls, listas separadas de ingredientes, envolturas y salsas. Las opciones con envoltura fija incluyen su identificador. |
| `GET` | `/api/pos/shifts/current` | Devuelve el turno abierto o responde 204 cuando no existe. |
| `POST` | `/api/pos/shifts/open` | Abre un turno con su fondo inicial o devuelve el que ya estaba abierto. |
| `GET` | `/api/pos/shifts/{shiftId}/report` | Devuelve ventas, pagos, movimientos y arqueo del turno. |
| `POST` | `/api/pos/shifts/{shiftId}/movements` | Registra un ingreso, retiro o gasto de efectivo. |
| `POST` | `/api/pos/shifts/{shiftId}/close` | Cierra el turno con efectivo contado y diferencia calculada. |
| `GET` | `/api/pos/customers/by-phone/{phone}/loyalty` | Busca un cliente por teléfono y devuelve su saldo y los canjes vigentes. |
| `POST` | `/api/pos/orders` | Crea un pedido local, recalcula sus precios en el servidor y registra sus pagos. |
| `GET` | `/api/pos/orders?status=en_preparacion&limit=50` | Lista pedidos recientes para la caja; el estado es opcional. |
| `GET` | `/api/pos/orders/{orderId}` | Devuelve el encabezado, los ítems y los pagos de un pedido. |
| `GET` | `/api/pos/orders/{orderId}/history` | Devuelve el historial cronológico de estados y responsables. |
| `POST` | `/api/pos/orders/{orderId}/cancel` | Cancela un pedido activo con motivo, revierte canjes y cancela sus pagos. |
| `GET` | `/api/customer/availability` | Indica a la aplicación de clientes si existe un turno abierto. No requiere sesión. |
| `GET` | `/api/customer/catalog` | Entrega a la aplicación de clientes el catálogo vigente. No requiere sesión. |
| `POST` | `/api/customer/orders` | Recibe pedidos idempotentes de una cuenta autenticada, valida el catálogo y deja el pago al recibir pendiente. Tiene límite por IP. |
| `GET` | `/api/customer/orders?limit=50` | Devuelve el historial reciente de la cuenta autenticada para restaurar Mis pedidos en Android. |
| `GET` | `/api/kitchen/orders` | Lista los pedidos en preparación para cocina. |
| `GET` | `/api/kitchen/orders/performance` | Calcula por tipo de entrega el tiempo promedio hasta quedar listo dentro del turno abierto. |
| `PATCH` | `/api/kitchen/orders/{orderId}/ready` | Pasa un pedido en preparación a listo, su estado final. |
| `POST` | `/api/kitchen/print-jobs/claim` | Reserva atómicamente la siguiente comanda pendiente para un equipo. |
| `POST` | `/api/kitchen/print-jobs/{claimToken}/complete` | Confirma que la comanda reservada fue enviada a la impresora. |
| `POST` | `/api/kitchen/print-jobs/{claimToken}/fail` | Libera la reserva y programa un reintento después de un fallo. |
| `POST` | `/api/auth/login` | Inicia una sesión del personal. |
| `GET` | `/api/auth/me` | Devuelve el usuario y los roles de la sesión. |
| `POST` | `/api/auth/logout` | Revoca la sesión actual. |
| `POST` | `/api/auth/bootstrap` | Crea el primer administrador usando `Auth__BootstrapKey`; solo funciona una vez. |
| `GET/POST/PUT` | `/api/admin/users` | Administra usuarios, roles, estado y cambio de contraseña. |
| `GET/POST/PUT` | `/api/admin/categories` | Lista, crea y edita categorías, estado y orden de exhibición. |
| `GET/POST/PUT` | `/api/admin/products` | Lista, crea y edita productos, precios, disponibilidad, orden y configuración. |
| `GET/POST/PUT` | `/api/admin/wrappers` | Administra envolturas. |
| `GET/POST/PUT` | `/api/admin/sauces` | Administra salsas. |
| `GET/PUT` | `/api/admin/products/{productId}/configuration` | Consulta o reemplaza opciones y envolturas de un roll configurable. |
| `GET/POST/PUT` | `/api/admin/promotions` | Administra el precio oferta y su vigencia por producto. El backend valida que sea menor al precio normal. |
| `POST` | `/api/admin/promotions/{promotionId}/disable` | Finaliza manualmente una oferta y restablece el precio normal. |
| `GET` | `/api/admin/rewards` | Lista la configuración de productos canjeables. |
| `POST` | `/api/admin/rewards` | Crea o actualiza coste, stock, límite y estado de un canje. |
| `DELETE` | `/api/admin/rewards/{rewardId}` | Desactiva un producto canjeable. |
| `GET` | `/api/admin/customers` | Busca clientes y muestra su saldo de puntos. |
| `GET` | `/api/admin/customers/{customerId}/points` | Devuelve el historial de movimientos de puntos. |
| `POST` | `/api/admin/customers/{customerId}/points/adjust` | Ajusta puntos manualmente con motivo y auditoría. |
| `GET` | `/api/admin/shifts` | Lista turnos con responsable, pedidos, ventas y diferencia de caja. |
| `GET` | `/api/admin/archives/months` | Lista los meses completos disponibles para respaldo local. |
| `GET` | `/api/admin/archives/{year}/{month}` | Genera el archivo mensual y entrega su SHA-256 en la cabecera `X-Archive-Sha256`. |
| `POST` | `/api/admin/archives/{year}/{month}/confirm` | Confirma el hash del respaldo sin eliminar información operativa. Se mantiene por compatibilidad con clientes anteriores. |
| `GET` | `/api/admin/kitchen/dashboard` | Entrega rendimiento de cocina por turno, canal y producto. |
| `PUT` | `/api/admin/kitchen/target` | Configura el objetivo de minutos de preparación. |

El cliente puede enviar los métodos `efectivo`, `tarjeta` o `edenred`. El backend valida productos, variantes, pagos y canjes contra PostgreSQL y nunca acepta el precio ni el coste en puntos enviados por la caja. Al confirmar un pedido con canjes, bloquea la cuenta de fidelización dentro de la transacción, vuelve a validar el saldo, descuenta los puntos, registra el movimiento y reduce el stock de canje. Los ejemplos completos están en `src/KameronSushi.Api/KameronSushi.Api.http`.

La creación de un pedido local exige un turno abierto y guarda su identificador en `pedidos.id_turno`. La apertura y el cierre guardan el usuario autenticado. Administración requiere `administrador`; caja requiere `caja` o `administrador`; cocina requiere `cocina` o `administrador`. `/health` permanece público por diseño.

La migración `007_kitchen_print_queue` agrega el estado de impresión a `pedidos`. Un trigger en PostgreSQL encola todos los pedidos nuevos que entren en estado `confirmado` o `en_preparacion`, sin depender de que provengan de caja o Android. La reserva usa bloqueo `FOR UPDATE SKIP LOCKED`, un token único y un arrendamiento temporal para que varios computadores de cocina no impriman simultáneamente la misma comanda. En la aplicación de escritorio se activa desde **Administración > Impresora > Imprimir comandas de cocina automáticamente**.

Las migraciones `009_order_lifecycle` y `010_direct_kitchen_preparation` crean el historial y aplican las transiciones válidas también en PostgreSQL. Caja y Android ingresan los pedidos aceptados directamente como `en_preparacion`; Cocina únicamente los marca `listo`. Los estados `listo` y `cancelado` son terminales. Al cancelar un pedido con canjes se restauran los puntos y el stock dentro de la misma transacción.

## Respaldo mensual local

Las migraciones `012_monthly_archives` y `013_archive_retention_policy` habilitan la generación de respaldos mensuales. Los períodos se cortan con la zona horaria `America/Santiago`. PostgreSQL conserva permanentemente la información; el respaldo local es una segunda copia y no ejecuta políticas automáticas de eliminación.

La aplicación descarga el JSON mensual, comprueba el SHA-256 enviado por la API y lo guarda comprimido. El archivo versión 2 contiene turnos, caja, pedidos, detalles, pagos, historial de estados, delivery, configuración de rolls, checkouts, eventos de pago y los campos historicos de WhatsApp (compatibilidad con respaldos anteriores). Usuarios, clientes, catálogo, saldos y movimientos de fidelización permanecen en PostgreSQL.

El endpoint histórico de confirmación únicamente registra que el hash fue validado. Nunca borra pedidos, turnos, mensajes, pagos ni sesiones. Cualquier política futura de retención deberá implementarse como una operación administrativa separada y explícita.

Para desarrollo con HTTPS:

```powershell
dotnet dev-certs https --trust
dotnet run --project src/KameronSushi.Api --launch-profile https
```

El perfil HTTPS utiliza `https://localhost:7227`. En Render, el proxy público realiza la redirección a HTTPS. La gestión de errores utiliza Problem Details. Guarda credenciales en secretos de usuario o variables de entorno, nunca en los archivos versionados de configuración.

## Despliegue Docker en Render

El `Dockerfile` publica la API con .NET 10 y ejecuta únicamente la imagen de runtime. En Render crea un Web Service con runtime Docker y deja el Dockerfile en la raíz del repositorio. La API escucha en `0.0.0.0` usando la variable `PORT` que proporciona Render; si no existe, el contenedor usa el puerto `10000`.

Configura al menos estas variables en **Environment** antes de probar el servicio:

```text
Database__Username
Database__Password
```

Para cargar fotografías de productos desde Administración agrega también:

```text
Cloudinary__CloudName
Cloudinary__ApiKey
Cloudinary__ApiSecret
```

El secreto de Cloudinary solo se configura en Render. La aplicación de escritorio envía imágenes JPG, PNG o WebP de hasta 5 MB al endpoint autenticado `POST /api/admin/products/{productId}/image`; el backend las transforma a 1000 x 1000, guarda la URL HTTPS en `productos.imagen_url` y el catálogo la entrega a Android. `DELETE /api/admin/products/{productId}/image` elimina el recurso y limpia la URL. La migración `016_product_images` garantiza que la columna exista.

El módulo Publicidad fue retirado, incluidos sus endpoints, formularios y almacenamiento de imágenes. La migración histórica `019_advertising_panels` se conserva para mantener compatibilidad con bases existentes. Las imágenes de productos siguen utilizando Cloudinary normalmente.


Render termina HTTPS en su proxy y reenvía el protocolo original mediante cabeceras `X-Forwarded-*`, que la API procesa antes de atender las solicitudes.

### Aderezos por producto

Administración puede consultar y guardar `GET/PUT /api/admin/products/{productId}/condiments` (rol administrador). La configuración incluye `enabled` y `options: [{name, available}]`, con hasta 12 aderezos gratis por producto y nombres de 1–40 caracteres. El catálogo devuelve `condimentOptions` con los nombres disponibles; una lista vacía omite el paso. La migración 036 conserva los valores heredados para productos sin configuración explícita y no modifica pedidos históricos.
