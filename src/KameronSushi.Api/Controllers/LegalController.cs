using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KameronSushi.Api.Controllers;

[ApiController, AllowAnonymous, Route("legal")]
public sealed class LegalController(IConfiguration configuration) : ControllerBase
{
    [HttpGet("privacy")]
    public ContentResult Privacy() => Html("Política de privacidad", PrivacyBody());

    [HttpGet("account-deletion")]
    public ContentResult AccountDeletion() => Html("Eliminación de cuenta", $"""
        <p class="eyebrow">Privacidad y datos personales</p>
        <h1>Eliminación de cuenta de Kameron Sushi</h1>
        <p class="lead">Puedes solicitar la eliminación de tu cuenta y de los datos personales asociados desde la aplicación o por correo electrónico.</p>

        <h2>Eliminar la cuenta desde la aplicación</h2>
        <ol>
          <li>Abre <strong>Kameron Sushi</strong> e inicia sesión.</li>
          <li>Entra en <strong>Mi cuenta</strong>.</li>
          <li>Presiona <strong>Eliminar mi cuenta</strong> y confirma la eliminación.</li>
        </ol>
        <p>La eliminación se procesa al confirmar. La sesión se cierra y ya no podrás acceder a la cuenta eliminada.</p>

        <h2>Solicitarla sin acceso a la aplicación</h2>
        <p>Escribe desde el correo asociado a tu cuenta a <a href="mailto:{EncodedContactEmail()}">{EncodedContactEmail()}</a> con el asunto <strong>Eliminar cuenta Kameron Sushi</strong>. Incluye el número de teléfono de la cuenta. Podremos pedirte información adicional únicamente para comprobar que eres su titular.</p>

        <h2>Datos que se eliminan</h2>
        <ul>
          <li>Cuenta, credenciales de acceso y sesiones.</li>
          <li>Nombre, teléfono, correo electrónico y vínculo con Google, cuando corresponda.</li>
          <li>Saldo y movimientos de puntos.</li>
          <li>Tokens de notificaciones y asociación con dispositivos.</li>
          <li>Direcciones, referencias y datos de contacto vinculados a pedidos anteriores.</li>
        </ul>

        <h2>Datos que pueden conservarse</h2>
        <p>Los pedidos y comprobantes que debamos mantener por obligaciones legales, tributarias, contables, resolución de controversias o prevención de fraude podrán conservarse durante el plazo aplicable. Al eliminar la cuenta, esos registros se desvinculan de ella y sus datos de contacto y entrega se anonimizan. Las copias de respaldo se eliminan conforme a los ciclos de seguridad de los proveedores.</p>

        <p class="callout">Consulta más detalles en la <a href="/legal/privacy">Política de privacidad de Kameron Sushi</a>.</p>
        """);

    private string PrivacyBody() => $"""
        <p class="eyebrow">Aplicación Android · cl.levelupworks.kameronsushi</p>
        <h1>Política de privacidad de Kameron Sushi</h1>
        <p class="updated"><strong>Última actualización:</strong> 12 de diciembre de 2026.</p>
        <p class="lead">Esta política explica qué datos trata la aplicación <strong>Kameron Sushi</strong>, para qué los utiliza, con quién puede compartirlos y cómo puedes ejercer tus derechos.</p>

        <h2>1. Responsable y alcance</h2>
        <p><strong>Kameron Sushi</strong> es responsable del tratamiento descrito en esta política. Esta política se aplica a la aplicación Android Kameron Sushi, su API y las funciones de cuenta, pedidos, delivery, fidelización y notificaciones. Para consultas o solicitudes sobre datos personales, escribe a <a href="mailto:{EncodedContactEmail()}">{EncodedContactEmail()}</a>.</p>

        <h2>2. Datos que recopilamos o tratamos</h2>
        <h3>Datos de cuenta e identidad</h3>
        <ul>
          <li>Nombre, número de teléfono y correo electrónico opcional.</li>
          <li>PIN de acceso, que se transforma criptográficamente y no se almacena en texto legible.</li>
          <li>Si eliges ingresar con Google: identificador de la cuenta de Google, nombre y correo electrónico entregados por Google. La aplicación recibe un token de identidad para validar el acceso; no recibe tu contraseña de Google.</li>
        </ul>

        <h3>Pedidos, entrega y fidelización</h3>
        <ul>
          <li>Productos, cantidades, personalizaciones, promociones, total, medio de pago seleccionado, tipo de entrega, estado y fecha del pedido.</li>
          <li>Nombre y teléfono de contacto del pedido.</li>
          <li>Para delivery: calle, número, comuna, zona, referencia y nombre de quien recibe.</li>
          <li>Saldo, acumulación y canje de puntos.</li>
          <li>Identificadores, estado, monto y trazabilidad de pagos y reembolsos procesados mediante Mercado Pago.</li>
        </ul>
        <p>Cuando eliges pagar en línea, la aplicación te dirige al entorno de Mercado Pago. Kameron Sushi recibe el identificador y estado de la operación, pero no recopila ni almacena números completos de tarjetas, códigos de seguridad ni credenciales bancarias.</p>

        <h3>Ubicación</h3>
        <p>Si presionas <strong>Detectar dirección y zona</strong> y otorgas permiso, la aplicación accede a la ubicación aproximada o precisa mientras utilizas esa función. La usa para obtener una dirección, comprobar que corresponde a La Serena y sugerir una zona de delivery. Kameron Sushi no recibe ni almacena las coordenadas de latitud y longitud: el servidor recibe la dirección y zona que revisas y confirmas. Puedes negar el permiso e ingresar la dirección manualmente. La aplicación no solicita ubicación en segundo plano.</p>

        <h3>Datos técnicos</h3>
        <ul>
          <li>Token de sesión, del que el servidor conserva únicamente una huella criptográfica, nombre descriptivo del dispositivo y fechas de creación, expiración o revocación.</li>
          <li>Token de Firebase Cloud Messaging, plataforma e identificador de instalación necesarios para enviar notificaciones.</li>
          <li>Dirección IP, fecha, ruta solicitada y datos técnicos básicos que pueden quedar temporalmente en registros de seguridad, diagnóstico y operación del servidor o de sus proveedores.</li>
        </ul>

        <h2>3. Cómo obtenemos los datos</h2>
        <p>Recibimos datos que proporcionas al registrarte, iniciar sesión, completar un pedido o configurar una entrega; datos producidos al usar la cuenta, como pedidos y puntos; y datos técnicos generados por el dispositivo, el servidor y los servicios indicados en la sección 6.</p>

        <h2>4. Para qué utilizamos los datos</h2>
        <ul>
          <li>Crear y administrar tu cuenta, autenticarte y mantener una sesión segura.</li>
          <li>Recibir, preparar, entregar y mostrar el historial y estado de tus pedidos.</li>
          <li>Calcular la cobertura y tarifa de delivery a partir de la dirección confirmada.</li>
          <li>Administrar puntos, canjes, promociones y beneficios.</li>
          <li>Enviar notificaciones operativas, por ejemplo cambios en el estado del pedido o información relevante del local, cuando estén habilitadas.</li>
          <li>Atender solicitudes, resolver errores, prevenir abuso o fraude y proteger la seguridad del servicio.</li>
          <li>Cumplir obligaciones legales, contables, tributarias y requerimientos válidos de autoridades.</li>
        </ul>
        <p>El tratamiento se realiza para prestar el servicio que solicitas, cumplir obligaciones legales y proteger la seguridad del servicio. Cuando corresponda, funciones opcionales como ubicación, notificaciones o acceso con Google dependen de tu elección o permiso.</p>

        <h2>5. Cuándo compartimos datos</h2>
        <p>El personal autorizado de Kameron Sushi puede acceder únicamente a los datos necesarios para preparar, entregar y administrar pedidos, atender clientes y operar el sistema. No vendemos datos personales, no los utilizamos para publicidad de terceros y no compartimos las coordenadas de ubicación con Kameron Sushi.</p>
        <p>Podemos comunicar datos cuando sea necesario para cumplir la ley, una orden válida, defender derechos o prevenir fraude y riesgos de seguridad. Si la organización cambia de titularidad, los datos podrán transferirse con las salvaguardas y avisos exigidos por la normativa aplicable.</p>

        <h2>6. Proveedores y categorías de terceros</h2>
        <p>Utilizamos proveedores que procesan información siguiendo sus propios términos y, cuando actúan por cuenta de Kameron Sushi, para las finalidades necesarias para prestar el servicio:</p>
        <ul>
          <li><strong>Render:</strong> alojamiento de la API, infraestructura y base de datos.</li>
          <li><strong>Google Identity Services:</strong> inicio de sesión con Google y validación de identidad cuando eliges esa opción.</li>
          <li><strong>Google Play services y servicios de ubicación/geocodificación de Android:</strong> obtención de la ubicación y conversión a una dirección cuando autorizas la función.</li>
          <li><strong>Firebase Cloud Messaging (Google):</strong> identificador de instalación y token necesarios para entregar notificaciones.</li>
          <li><strong>Cloudinary:</strong> alojamiento y entrega de imágenes del catálogo; al descargarlas puede recibir datos técnicos de la solicitud, como la dirección IP.</li>
          <li><strong>Mercado Pago:</strong> procesamiento de pagos en línea, prevención de fraude y gestión de reembolsos cuando eliges ese medio de pago.</li>
        </ul>
        <p>Estos proveedores pueden tratar datos en Chile o en otros países donde operan. Aplicamos medidas contractuales y de seguridad apropiadas para las transferencias internacionales que correspondan. Puedes consultar las políticas de <a href="https://policies.google.com/privacy" rel="noopener noreferrer">Google</a>, <a href="https://firebase.google.com/support/privacy" rel="noopener noreferrer">Firebase</a>, <a href="https://render.com/privacy" rel="noopener noreferrer">Render</a>, <a href="https://cloudinary.com/privacy" rel="noopener noreferrer">Cloudinary</a> y <a href="https://www.mercadopago.cl/privacidad" rel="noopener noreferrer">Mercado Pago</a>.</p>

        <h2>7. Conservación</h2>
        <ul>
          <li><strong>Cuenta y perfil:</strong> mientras la cuenta esté activa o hasta que solicites su eliminación.</li>
          <li><strong>Sesiones:</strong> hasta su vencimiento, cierre de sesión, revocación o eliminación de la cuenta.</li>
          <li><strong>Notificaciones:</strong> mientras el dispositivo esté registrado y activo, hasta que cierres sesión, lo desactives o elimines la cuenta.</li>
          <li><strong>Pedidos y registros comerciales:</strong> durante el tiempo necesario para operar el servicio y cumplir obligaciones legales, contables o tributarias, resolver controversias y prevenir fraude. Al eliminar la cuenta se desvinculan y anonimizan como se explica en la sección 9.</li>
          <li><strong>Registros técnicos y respaldos:</strong> durante periodos limitados definidos por necesidades de seguridad y por los ciclos de respaldo de los proveedores.</li>
        </ul>
        <p>Una vez cumplida la finalidad y los plazos aplicables, los datos se eliminan o anonimizan de forma segura.</p>

        <h2>8. Seguridad</h2>
        <p>Aplicamos medidas técnicas y organizativas razonables, entre ellas HTTPS para los datos en tránsito, acceso restringido, sesiones revocables, almacenamiento de la huella criptográfica de los tokens y transformación del PIN mediante PBKDF2 con sal aleatoria. Ningún sistema es completamente infalible; si detectamos un incidente, actuaremos y notificaremos cuando la ley lo exija.</p>

        <h2>9. Eliminación de cuenta y datos</h2>
        <p>Puedes eliminar tu cuenta en <strong>Mi cuenta &gt; Eliminar mi cuenta</strong>. También puedes solicitarlo desde la página pública de <a href="/legal/account-deletion">eliminación de cuenta</a>. Al eliminarla se borran la cuenta, las credenciales, sesiones, datos de contacto, puntos y dispositivos de notificación. Los pedidos que deban conservarse como registro comercial quedan sin vínculo con la cuenta y con los datos de entrega anonimizados.</p>

        <h2>10. Tus derechos</h2>
        <p>Puedes solicitar acceso a tus datos, su rectificación o actualización, eliminación, oposición al tratamiento y los demás derechos reconocidos por la normativa aplicable, incluidos portabilidad y bloqueo cuando correspondan. También puedes retirar permisos opcionales desde los ajustes de Android; retirarlos no afecta el tratamiento realizado válidamente con anterioridad.</p>
        <p>Para ejercer un derecho, escribe a <a href="mailto:{EncodedContactEmail()}">{EncodedContactEmail()}</a> e indica tu solicitud y el teléfono o correo asociado. Podremos pedir información razonable para verificar tu identidad. Responderemos dentro de los plazos legales aplicables.</p>

        <h2>11. Niños, niñas y adolescentes</h2>
        <p>La aplicación no está dirigida específicamente a niños. Si una persona no tiene capacidad legal para crear una cuenta o realizar un pedido por sí sola, debe utilizar el servicio con autorización y supervisión de su madre, padre o representante legal.</p>

        <h2>12. Cambios a esta política</h2>
        <p>Podemos actualizar esta política si cambian las funciones, los proveedores o las obligaciones legales. Publicaremos la versión vigente en esta misma URL e indicaremos su fecha de actualización. Cuando un cambio sea sustancial, lo comunicaremos por un medio apropiado.</p>

        <p class="callout"><strong>Contacto de privacidad:</strong> <a href="mailto:{EncodedContactEmail()}">{EncodedContactEmail()}</a></p>
        """;

    private string ContactEmail() => configuration["Legal:ContactEmail"] ?? "REEMPLAZAR_CORREO_DE_CONTACTO";
    private string EncodedContactEmail() => WebUtility.HtmlEncode(ContactEmail());

    private ContentResult Html(string title, string body)
    {
        Response.Headers.CacheControl = "public, max-age=3600";
        Response.Headers.XContentTypeOptions = "nosniff";
        return Content($$"""
            <!doctype html>
            <html lang="es-CL">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <meta name="color-scheme" content="light">
              <title>{{WebUtility.HtmlEncode(title)}} · Kameron Sushi</title>
              <style>
                :root{--accent:#a72828;--accent-dark:#781c1c;--ink:#211d1b;--muted:#625b57;--line:#e6ded9;--surface:#fff8f4}
                *{box-sizing:border-box}
                body{margin:0;background:#fff;color:var(--ink);font-family:Arial,"Helvetica Neue",sans-serif;font-size:16px;line-height:1.65}
                main{width:min(900px,100%);margin:0 auto;padding:48px 24px 64px}
                h1{margin:.15em 0 .35em;color:var(--accent-dark);font-size:clamp(2rem,5vw,3.2rem);line-height:1.1;letter-spacing:-.025em}
                h2{margin:2em 0 .5em;padding-top:.2em;color:var(--accent-dark);font-size:1.45rem;line-height:1.25;border-top:1px solid var(--line)}
                h3{margin:1.4em 0 .25em;font-size:1.05rem}
                p,ul,ol{margin:.65em 0 1em}
                li+li{margin-top:.35em}
                a{color:var(--accent);text-decoration-thickness:1px;text-underline-offset:3px}
                a:hover{color:var(--accent-dark)}
                .eyebrow{margin:0;color:var(--accent);font-size:.78rem;font-weight:700;letter-spacing:.09em;text-transform:uppercase}
                .lead{max-width:750px;color:#3f3935;font-size:1.16rem}
                .updated{color:var(--muted);font-size:.92rem}
                .callout{margin-top:2rem;padding:18px 20px;background:var(--surface);border-left:4px solid var(--accent);border-radius:4px}
                footer{margin-top:3rem;padding-top:1.2rem;border-top:1px solid var(--line);color:var(--muted);font-size:.9rem}
                @media(max-width:600px){main{padding:32px 18px 48px}ul,ol{padding-left:1.4rem} }
              </style>
            </head>
            <body>
              <main>
                {{body}}
                <footer>Kameron Sushi · Contacto: <a href="mailto:{{EncodedContactEmail()}}">{{EncodedContactEmail()}}</a></footer>
              </main>
            </body>
            </html>
            """, "text/html; charset=utf-8");
    }
}
