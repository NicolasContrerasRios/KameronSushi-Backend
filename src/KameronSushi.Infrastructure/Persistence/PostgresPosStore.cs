using System.Data;
using System.Globalization;
using System.Text.Json;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Pos;
using KameronSushi.Application.Payments;
using Npgsql;
using NpgsqlTypes;

namespace KameronSushi.Infrastructure.Persistence;

public sealed partial class PostgresPosStore(NpgsqlDataSource dataSource) : IPosStore, IPreparationRequestStore
{
    public async Task<CheckoutReservation> ReserveCheckoutAsync(
        Guid clientOrderId, long userId, CancellationToken cancellationToken)
    {
        if (clientOrderId == Guid.Empty) throw new ArgumentException("Identificador de compra inválido.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var operationLock = connection.CreateCommand())
        {
            operationLock.Transaction = transaction;
            operationLock.CommandText = "SELECT pg_advisory_xact_lock(hashtextextended(@id::text, 0));";
            operationLock.Parameters.AddWithValue("id", clientOrderId);
            await operationLock.ExecuteNonQueryAsync(cancellationToken);
        }
        var shiftId = await GetOpenShiftIdAsync(connection, transaction, cancellationToken)
            ?? throw new ArgumentException("No hay un turno abierto para reservar el pedido.");
        if (await GetCreatedOrderByClientIdAsync(connection, transaction, clientOrderId, cancellationToken) is not null)
            throw new ArgumentException("Esta compra ya se guardó. Actualiza los pedidos antes de continuar.");
        var existing = await ReadCheckoutReservationAsync(connection, transaction, clientOrderId, userId, shiftId, cancellationToken);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return existing;
        }
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO reservas_pedido_caja(id_operacion_cliente, id_turno, numero_turno, id_usuario)
            VALUES(@id, @shift, siguiente_numero_pedido_turno(@shift), @user)
            RETURNING numero_turno;
            """;
        command.Parameters.AddWithValue("id", clientOrderId);
        command.Parameters.AddWithValue("shift", shiftId);
        command.Parameters.AddWithValue("user", userId);
        var number = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return new CheckoutReservation(clientOrderId, shiftId, number);
    }

    private static async Task<CheckoutReservation?> ReadCheckoutReservationAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid operationId, long userId,
        long shiftId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id_turno, numero_turno, id_usuario FROM reservas_pedido_caja WHERE id_operacion_cliente = @id;";
        command.Parameters.AddWithValue("id", operationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        if (reader.GetInt64(2) != userId) throw new ArgumentException("La reserva pertenece a otro usuario.");
        if (reader.GetInt64(0) != shiftId)
            throw new ArgumentException("El turno de este pedido ya cerró. Inicia una nueva compra en el turno actual.");
        return new CheckoutReservation(operationId, shiftId, reader.GetInt32(1));
    }

    public async Task<IReadOnlyList<ComplementRecommendation>> GetComplementRecommendationsAsync(
        IReadOnlyList<long> productIds, IReadOnlyList<long> candidateIds, CancellationToken cancellationToken)
    {
        if (candidateIds.Count == 0) return [];
        if (productIds.Count > 20 || candidateIds.Count > 60 || productIds.Concat(candidateIds).Any(id => id <= 0))
            throw new ArgumentException("La selección de productos para sugerencias no es válida.");
        await using var command = dataSource.CreateCommand("""
            WITH eligible_orders AS (
                SELECT id_pedido FROM pedidos
                 WHERE es_prueba = FALSE AND estado <> 'cancelado'
                   AND creado_en >= NOW() - INTERVAL '90 days'
            ), related_orders AS (
                SELECT DISTINCT d.id_pedido FROM detalle_pedidos d
                JOIN eligible_orders e ON e.id_pedido = d.id_pedido
                 WHERE d.id_producto = ANY(@product_ids)
            )
            SELECT p.id_producto,
                   COUNT(DISTINCT d.id_pedido) FILTER (WHERE r.id_pedido IS NOT NULL) AS related_count,
                   COUNT(DISTINCT d.id_pedido) AS popular_count
              FROM productos p
              JOIN categorias c ON c.id_categoria = p.id_categoria
              LEFT JOIN detalle_pedidos d ON d.id_producto = p.id_producto
                   AND d.id_pedido IN (SELECT id_pedido FROM eligible_orders)
              LEFT JOIN related_orders r ON r.id_pedido = d.id_pedido
             WHERE p.id_producto = ANY(@candidate_ids) AND NOT (p.id_producto = ANY(@product_ids))
               AND p.activo = TRUE AND p.disponible = TRUE AND c.activa = TRUE
               AND p.requiere_configuracion = FALSE
             GROUP BY p.id_producto
             ORDER BY related_count DESC, popular_count DESC, p.orden, p.nombre_producto
             LIMIT 60;
            """);
        command.Parameters.AddWithValue("product_ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint, productIds.Distinct().ToArray());
        command.Parameters.AddWithValue("candidate_ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint, candidateIds.Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<ComplementRecommendation>();
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new(reader.GetInt64(0), reader.GetInt64(1) > 0 ? "together" : reader.GetInt64(2) > 0 ? "popular" : "suggested"));
        return result;
    }

    public async Task<IReadOnlyList<CatalogProduct>> GetCatalogAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var products = new List<ProductBuilder>();

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT p.id_producto, p.nombre_producto, c.nombre_categoria, p.descripcion,
                       CASE WHEN pa.id_promocion IS NOT NULL
                                  AND pa.activa = TRUE
                                  AND pa.precio_oferta IS NOT NULL
                                  AND pa.precio_oferta < p.precio
                                  AND (pa.vigente_desde IS NULL OR pa.vigente_desde <= NOW())
                                  AND (pa.vigente_hasta IS NULL OR pa.vigente_hasta > NOW())
                            THEN pa.precio_oferta ELSE p.precio END AS precio_vigente,
                       CASE WHEN pa.id_promocion IS NOT NULL
                                  AND pa.activa = TRUE
                                  AND pa.precio_oferta IS NOT NULL
                                  AND pa.precio_oferta < p.precio
                                  AND (pa.vigente_desde IS NULL OR pa.vigente_desde <= NOW())
                                  AND (pa.vigente_hasta IS NULL OR pa.vigente_hasta > NOW())
                            THEN p.precio ELSE NULL END AS precio_original,
                       p.imagen_url, p.disponible, p.requiere_configuracion,
                       p.cantidad_rolls_promocion, p.cantidad_salsas_promocion
                  FROM productos p
                  JOIN categorias c ON c.id_categoria = p.id_categoria
                  LEFT JOIN promociones_admin pa ON pa.id_producto = p.id_producto
                 WHERE p.activo = TRUE AND c.activa = TRUE
                   AND NOT EXISTS(SELECT 1 FROM salsas sx WHERE sx.id_producto_extra=p.id_producto AND NOT sx.activa)
                 ORDER BY c.orden, p.orden, p.nombre_producto;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                products.Add(new ProductBuilder(
                    reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetDecimal(4),
                    reader.IsDBNull(5) ? null : reader.GetDecimal(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.GetBoolean(7), reader.GetBoolean(8), reader.GetInt32(9), reader.GetInt32(10)));
            }
        }

        await LoadBeverageOptionsAsync(connection,products,cancellationToken);
        await LoadProductCondimentsAsync(connection,products,cancellationToken);
        var configurableIds = products.Where(product => product.RequiresConfiguration).Select(product => product.Id).ToArray();
        if (configurableIds.Length == 0)
        {
            return products.Select(ToCatalogProduct).ToList();
        }

        var options = new Dictionary<long, List<OptionRow>>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT id_producto, id_opcion_roll, numero_opcion, nombre, ingredientes,
                       id_producto_envoltura_fija
                  FROM opciones_roll
                 WHERE activa = TRUE AND id_producto = ANY(@product_ids)
                 ORDER BY id_producto, numero_opcion;
                """;
            command.Parameters.AddWithValue("product_ids", configurableIds);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new OptionRow(reader.GetInt64(1), reader.GetInt64(0), reader.GetInt16(2), reader.GetString(3), reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetInt64(5));
                Add(options, reader.GetInt64(0), row);
            }
        }

        var wrappers = new Dictionary<long, List<WrapperRow>>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT pe.id_producto, pe.id_producto_envoltura, e.nombre,
                       pe.precio_adicional, pe.predeterminada,
                       (e.activa = TRUE AND pe.activa = TRUE) AS disponible
                  FROM producto_envolturas pe
                  JOIN envolturas e ON e.id_envoltura = pe.id_envoltura
                 WHERE pe.id_producto = ANY(@product_ids)
                 ORDER BY pe.id_producto, disponible DESC, pe.predeterminada DESC, pe.precio_adicional, e.nombre;
                """;
            command.Parameters.AddWithValue("product_ids", configurableIds);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                Add(wrappers, reader.GetInt64(0), new WrapperRow(
                    reader.GetInt64(1), reader.GetInt64(0), reader.GetString(2), reader.GetDecimal(3), reader.GetBoolean(4), reader.GetBoolean(5)));
            }
        }

        var sauces = new List<CatalogSauce>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT s.id_salsa,s.nombre,s.descripcion,
                       CASE WHEN p.activo AND p.disponible AND p.precio>0 THEN p.id_producto END,
                       COALESCE(CASE WHEN pa.activa AND pa.precio_oferta<p.precio
                           AND (pa.vigente_desde IS NULL OR pa.vigente_desde<=NOW())
                           AND (pa.vigente_hasta IS NULL OR pa.vigente_hasta>NOW())
                           THEN pa.precio_oferta END,p.precio,0)
                  FROM salsas s LEFT JOIN productos p ON p.id_producto=s.id_producto_extra
                  LEFT JOIN promociones_admin pa ON pa.id_producto=p.id_producto
                 WHERE s.activa AND s.incluida ORDER BY s.nombre;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                sauces.Add(new CatalogSauce(
                    reader.GetInt64(0), reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),reader.IsDBNull(3)?null:reader.GetInt64(3),reader.GetDecimal(4)));
            }
        }

        foreach (var product in products.Where(product => product.RequiresConfiguration))
        {
            options.TryGetValue(product.Id, out var configuredOptions);
            wrappers.TryGetValue(product.Id, out var configuredWrappers);
            var productWrappers = configuredWrappers ?? [];
            if (product.Category.Equals("Hand rolls", StringComparison.OrdinalIgnoreCase))
                productWrappers = productWrappers.Where(wrapper => wrapper.Name.Equals("Panko", StringComparison.OrdinalIgnoreCase)).ToList();
            var availableWrappers = productWrappers.Where(wrapper => wrapper.Available).ToList();
            var productOptions = (configuredOptions ?? [])
                .Select(option => product.Category.Equals("Hand rolls", StringComparison.OrdinalIgnoreCase)
                    ? option with { FixedWrapperId = availableWrappers.FirstOrDefault()?.Id }
                    : option)
                .Where(option => option.FixedWrapperId is null ||
                                 availableWrappers.Any(wrapper => wrapper.Id == option.FixedWrapperId))
                .ToList();

            product.Wrappers.AddRange(productWrappers.Select(wrapper => new CatalogWrapper(
                wrapper.Id, wrapper.SourceProductId, wrapper.Name, wrapper.PriceAdjustment, wrapper.IsDefault, wrapper.Available)));

            if (productOptions.Count == 0 || availableWrappers.Count == 0 ||
                sauces.Count == 0)
            {
                product.Available = false;
                continue;
            }

            product.Options.AddRange(productOptions.Select(option => new CatalogRollOption(
                option.Id, option.SourceProductId, option.Number, option.Name, option.Ingredients, option.FixedWrapperId)));
            product.Sauces.AddRange(sauces);

            var defaultSauce = sauces.FirstOrDefault(sauce => sauce.Name.Equals("Soya", StringComparison.OrdinalIgnoreCase))
                ?? sauces[0];
            if (product.Category.Equals("Hand rolls", StringComparison.OrdinalIgnoreCase))
            {
                var option = productOptions[0];
                product.Selections.AddRange(availableWrappers.Select(wrapper => new CatalogSelection(
                    option.Id, wrapper.Id, defaultSauce.SauceId, wrapper.Name,
                    $"Envoltura: {wrapper.Name}", wrapper.PriceAdjustment)));
            }
            else
            {
                foreach (var option in productOptions)
                {
                    var wrapper = option.FixedWrapperId is long fixedWrapperId
                        ? availableWrappers.FirstOrDefault(value => value.Id == fixedWrapperId)
                        : availableWrappers.FirstOrDefault(value => value.IsDefault) ?? availableWrappers[0];
                    if (wrapper is null) continue;
                    var label = $"N.º {option.Number} · {option.Ingredients}";
                    var details = option.FixedWrapperId is null ? label : $"{label} · Envoltura: {wrapper.Name}";
                    product.Selections.Add(new CatalogSelection(
                        option.Id, wrapper.Id, defaultSauce.SauceId, label, details, wrapper.PriceAdjustment));
                }
            }
        }

        var promotionProducts = products.Where(product => product.PromotionRollCount > 0).ToList();
        if (promotionProducts.Count > 0)
        {
            var promotionOptions = new List<OptionRow>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT o.id_opcion_roll,o.id_producto,o.numero_opcion,o.nombre,o.ingredientes,o.id_producto_envoltura_fija
                      FROM opciones_roll o
                      JOIN productos p ON p.id_producto=o.id_producto
                      JOIN categorias c ON c.id_categoria=p.id_categoria
                     WHERE o.activa=TRUE AND p.activo=TRUE AND p.disponible=TRUE
                       AND c.nombre_categoria='Rolls'
                       AND p.nombre_producto NOT ILIKE 'Premium %'
                       AND o.numero_opcion BETWEEN 1 AND 44
                     ORDER BY o.numero_opcion;
                    """;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    promotionOptions.Add(new OptionRow(reader.GetInt64(0),reader.GetInt64(1),reader.GetInt16(2),reader.GetString(3),reader.GetString(4),reader.IsDBNull(5)?null:reader.GetInt64(5)));
            }
            var sourceIds = promotionOptions.Select(option => option.SourceProductId).Distinct().ToArray();
            var promotionWrappers = new List<WrapperRow>();
            if (sourceIds.Length > 0)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT pe.id_producto_envoltura,pe.id_producto,e.nombre,pe.precio_adicional,pe.predeterminada,
                           (e.activa=TRUE AND pe.activa=TRUE) AS disponible
                      FROM producto_envolturas pe JOIN envolturas e ON e.id_envoltura=pe.id_envoltura
                     WHERE pe.id_producto=ANY(@ids)
                     ORDER BY pe.id_producto,disponible DESC,pe.precio_adicional,pe.predeterminada DESC,e.nombre;
                    """;
                command.Parameters.AddWithValue("ids",sourceIds);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while(await reader.ReadAsync(cancellationToken))
                    promotionWrappers.Add(new WrapperRow(reader.GetInt64(0),reader.GetInt64(1),reader.GetString(2),reader.GetDecimal(3),reader.GetBoolean(4),reader.GetBoolean(5)));
            }
            foreach(var promotion in promotionProducts)
            {
                promotion.Options.AddRange(promotionOptions.Select(option=>new CatalogRollOption(option.Id,option.SourceProductId,option.Number,option.Name,option.Ingredients,option.FixedWrapperId)));
                promotion.Wrappers.AddRange(promotionWrappers.Select(wrapper=>new CatalogWrapper(wrapper.Id,wrapper.SourceProductId,wrapper.Name,wrapper.PriceAdjustment,wrapper.IsDefault,wrapper.Available)));
                promotion.Sauces.AddRange(sauces);
                if(promotionOptions.Count==0 || !promotionWrappers.Any(wrapper=>wrapper.Available) || sauces.Count==0) promotion.Available=false;
            }
        }

        return products.Select(ToCatalogProduct).ToList();
    }

    public async Task<CreatedOrder> CreateCustomerOrderAsync(
        CreateCustomerOrder command,
        long? authenticatedCustomerId,
        CancellationToken cancellationToken)
    {
        if (command.ClientOrderId == Guid.Empty)
            throw new ArgumentException("El identificador de la operación es obligatorio.");

        var items = command.Items ?? [];
        var rewardItems = (command.Rewards ?? []).GroupBy(x => x.RewardProductId)
            .Select(x => new CreateRewardItem(x.Key, x.Sum(y => y.Quantity))).ToList();
        if (items.Count == 0 && rewardItems.Count == 0) throw new ArgumentException("El pedido debe contener al menos un producto o canje.");
        if (items.Count > 100) throw new ArgumentException("El pedido no puede contener más de 100 líneas.");
        if (items.Any(item => item.Quantity is <= 0 or > 100))
            throw new ArgumentException("Cada cantidad debe estar entre 1 y 100.");
        if (rewardItems.Any(item => item.Quantity is <= 0 or > 20)) throw new ArgumentException("Cada canje debe tener entre 1 y 20 unidades.");
        if (rewardItems.Count > 0 && authenticatedCustomerId is null) throw new ArgumentException("Inicia sesión para canjear puntos.");

        var deliveryType = command.DeliveryType?.Trim().ToLowerInvariant() switch
        {
            "retiro" => "retiro",
            "delivery" => "delivery",
            _ => throw new ArgumentException("El tipo de entrega debe ser retiro o delivery.")
        };
        var isMercadoPago = string.Equals(command.PaymentMethod?.Trim(), "mercadopago", StringComparison.OrdinalIgnoreCase);
        if (isMercadoPago && rewardItems.Count > 0)
            throw new ArgumentException("Los canjes de puntos todavía no están disponibles con pago en línea.");
        var paymentMethod = isMercadoPago ? "tarjeta" : NormalizePaymentMethod(command.PaymentMethod ?? string.Empty);
        var initialOrderStatus = isMercadoPago ? "pendiente_pago" : "en_preparacion";
        var customerName = RequiredCustomerText(command.Customer?.Name, "nombre", 150);
        var customerPhone = RequiredCustomerText(command.Customer?.Phone, "teléfono", 20);

        CustomerDeliveryAddress? delivery = null;
        if (deliveryType == "delivery")
        {
            delivery = command.Delivery
                ?? throw new ArgumentException("La dirección es obligatoria para delivery.");
            _ = RequiredCustomerText(delivery.Street, "calle", 150);
            _ = RequiredCustomerText(delivery.Number, "número", 20);
            _ = RequiredCustomerText(delivery.County, "comuna", 100);
            if (!string.Equals(delivery.County.Trim(), "La Serena", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("El delivery solo está disponible dentro de La Serena.");
            }
            if (delivery.Reference?.Length > 1000)
                throw new ArgumentException("La referencia no puede superar 1000 caracteres.");
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await SetAuditContextAsync(connection, transaction, null, "app_android", null, cancellationToken);

        await using (var lockCommand = connection.CreateCommand())
        {
            lockCommand.Transaction = transaction;
            lockCommand.CommandText = "SELECT pg_advisory_xact_lock(hashtextextended(@client_order_id::text, 0));";
            lockCommand.Parameters.AddWithValue("client_order_id", command.ClientOrderId);
            await lockCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        var existingOrder = await GetCreatedOrderByClientIdAsync(
            connection, transaction, command.ClientOrderId, cancellationToken);
        if (existingOrder is not null)
        {
            await using var ownerCheck = new NpgsqlCommand("SELECT id_cliente FROM pedidos WHERE id_pedido=@id",connection,transaction);
            ownerCheck.Parameters.AddWithValue("id",existingOrder.OrderId);
            var owner=await ownerCheck.ExecuteScalarAsync(cancellationToken);
            if(authenticatedCustomerId is null || owner is null || owner is DBNull || Convert.ToInt64(owner)!=authenticatedCustomerId)
                throw new ArgumentException("La operación no pertenece a esta cuenta.");
            await transaction.CommitAsync(cancellationToken);
            return existingOrder;
        }

        var shiftId = await GetOpenShiftIdAsync(connection, transaction, cancellationToken)
            ?? throw new ArgumentException("LOCAL_CLOSED: El local está cerrado y no está recibiendo pedidos en este momento.");
        await PostgresOrderingStore.EnsureAcceptingAsync(connection, transaction, shiftId, cancellationToken);

        var validatedItems = new List<ValidatedItem>();
        foreach (var item in items)
        {
            validatedItems.Add(await ValidateItemAsync(connection, transaction, item, false, cancellationToken));
        }
        var subtotal = validatedItems.Sum(item => item.UnitPrice * item.Quantity);
        if (subtotal < 0) throw new ArgumentException("El total del pedido no es válido.");
        var shippingCost = delivery is null ? 0 : KameronSushi.Shared.DeliveryZones.GetFee(delivery.Zone);
        var total = subtotal + shippingCost;

        var paymentPending = DeferredPaymentRules.IsCustomerPaymentPending(total, isMercadoPago);
        var preparation = await LockAcceptedPreparationAsync(connection, transaction, command,
            authenticatedCustomerId, shiftId, total, cancellationToken);
        var customerId = authenticatedCustomerId ?? await GetOrCreateCustomerAsync(
            connection, transaction, customerName, customerPhone, cancellationToken);
        LoyaltyAccount? loyaltyAccount = null;
        var validatedRewards = new List<ValidatedReward>();
        if (rewardItems.Count > 0)
        {
            loyaltyAccount = await LockLoyaltyAccountAsync(connection, transaction, customerId, cancellationToken)
                ?? throw new ArgumentException("La cuenta de puntos no está activa.");
            foreach (var reward in rewardItems) validatedRewards.Add(await ValidateRewardAsync(connection, transaction, reward, cancellationToken));
            if (validatedRewards.Sum(x => x.PointsCost * x.Quantity) > loyaltyAccount.Points)
                throw new ArgumentException("No tienes puntos suficientes para este canje.");
        }

        long orderId;
        int orderNumber;
        DateTimeOffset createdAt;
        await using (var orderCommand = connection.CreateCommand())
        {
            orderCommand.Transaction = transaction;
            orderCommand.CommandText = """
                INSERT INTO pedidos
                    (id_cliente, id_turno, estado, subtotal, descuento, tipo_entrega,
                     canal_origen, costo_envio, id_operacion_cliente, observaciones, telefono_contacto, pago_pendiente, es_prueba)
                VALUES
                    (@customer_id, @shift_id, @initial_status, @subtotal, 0, @delivery_type,
                     'web', @shipping_cost, @client_order_id, 'Pedido creado desde la aplicación Android', @contact_phone, @payment_pending,
                     (SELECT es_prueba FROM turnos WHERE id_turno = @shift_id))
                RETURNING id_pedido, numero_turno, creado_en;
                """;
            orderCommand.Parameters.AddWithValue("customer_id", customerId);
            orderCommand.Parameters.AddWithValue("shift_id", shiftId);
            orderCommand.Parameters.AddWithValue("initial_status", initialOrderStatus);
            orderCommand.Parameters.AddWithValue("subtotal", subtotal);
            orderCommand.Parameters.AddWithValue("shipping_cost", shippingCost);
            orderCommand.Parameters.AddWithValue("delivery_type", deliveryType);
            orderCommand.Parameters.AddWithValue("client_order_id", command.ClientOrderId);
            orderCommand.Parameters.AddWithValue("contact_phone", NormalizeOptionalContactPhone(customerPhone)!);
            orderCommand.Parameters.AddWithValue("payment_pending", paymentPending);
            await using var reader = await orderCommand.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            orderId = reader.GetInt64(0);
            orderNumber = reader.GetInt32(1);
            createdAt = reader.GetFieldValue<DateTimeOffset>(2);
        }

        if (delivery is not null)
        {
            await using var deliveryCommand = connection.CreateCommand();
            deliveryCommand.Transaction = transaction;
            deliveryCommand.CommandText = """
                INSERT INTO entregas_pedido
                    (id_pedido, nombre_receptor, telefono_receptor, calle, numero, comuna, referencia)
                VALUES
                    (@order_id, @name, @phone, @street, @number, @county, @reference);
                """;
            deliveryCommand.Parameters.AddWithValue("order_id", orderId);
            deliveryCommand.Parameters.AddWithValue("name", customerName);
            deliveryCommand.Parameters.AddWithValue("phone", customerPhone);
            deliveryCommand.Parameters.AddWithValue("street", delivery.Street.Trim());
            deliveryCommand.Parameters.AddWithValue("number", delivery.Number.Trim());
            deliveryCommand.Parameters.AddWithValue("county", delivery.County.Trim());
            deliveryCommand.Parameters.Add("reference", NpgsqlDbType.Text).Value =
                $"Zona: {delivery.Zone}. {delivery.Reference}".Trim();
            await deliveryCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var item in validatedItems)
        {
            long detailId;
            await using (var detailCommand = connection.CreateCommand())
            {
                detailCommand.Transaction = transaction;
                detailCommand.CommandText = """
                    INSERT INTO detalle_pedidos
                        (id_pedido, id_producto, nombre_producto, cantidad, precio_unitario, observaciones)
                    VALUES (@order_id, @product_id, @name, @quantity, @unit_price, @details)
                    RETURNING id_detalle;
                    """;
                detailCommand.Parameters.AddWithValue("order_id", orderId);
                detailCommand.Parameters.AddWithValue("product_id", item.ProductId);
                detailCommand.Parameters.AddWithValue("name", item.Name);
                detailCommand.Parameters.AddWithValue("quantity", item.Quantity);
                detailCommand.Parameters.AddWithValue("unit_price", item.UnitPrice);
                detailCommand.Parameters.Add("details", NpgsqlDbType.Text).Value = (object?)item.Details ?? DBNull.Value;
                detailId = Convert.ToInt64(await detailCommand.ExecuteScalarAsync(cancellationToken));
            }

            if (!item.RequiresConfiguration) continue;
            await using var configurationCommand = connection.CreateCommand();
            configurationCommand.Transaction = transaction;
            configurationCommand.CommandText = """
                INSERT INTO configuracion_roll_pedido
                    (id_detalle, id_opcion_roll, id_producto_envoltura, id_salsa, configuracion_snapshot)
                VALUES (@detail_id, @option_id, @wrapper_id, @sauce_id, @snapshot);
                """;
            configurationCommand.Parameters.AddWithValue("detail_id", detailId);
            configurationCommand.Parameters.AddWithValue("option_id", item.OptionId!.Value);
            configurationCommand.Parameters.AddWithValue("wrapper_id", item.ProductWrapperId!.Value);
            configurationCommand.Parameters.AddWithValue("sauce_id", item.SauceId!.Value);
            configurationCommand.Parameters.AddWithValue("snapshot", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(new
            {
                opcion = item.OptionNumber,
                ingredientes = item.Ingredients,
                envoltura = item.WrapperName,
                salsa = item.SauceName
            }));
            await configurationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var reward in validatedRewards)
        {
            await using var rewardCommand = connection.CreateCommand();
            rewardCommand.Transaction = transaction;
            rewardCommand.CommandText = """
                INSERT INTO detalle_pedidos(id_pedido,id_producto,nombre_producto,cantidad,precio_unitario,puntos_unitarios,tipo_item,observaciones)
                VALUES(@order,@product,@name,@quantity,0,@points,'canje','Producto canjeado desde la aplicación');
                UPDATE productos_canje SET stock_disponible=CASE WHEN stock_disponible IS NULL THEN NULL ELSE stock_disponible-@quantity END,
                    actualizado_en=NOW() WHERE id_producto_canje=@reward;
                """;
            rewardCommand.Parameters.AddWithValue("order",orderId); rewardCommand.Parameters.AddWithValue("product",reward.ProductId);
            rewardCommand.Parameters.AddWithValue("name",reward.Name); rewardCommand.Parameters.AddWithValue("quantity",reward.Quantity);
            rewardCommand.Parameters.AddWithValue("points",reward.PointsCost); rewardCommand.Parameters.AddWithValue("reward",reward.RewardProductId);
            await rewardCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        if (total > 0) await using (var paymentCommand = connection.CreateCommand())
        {
            paymentCommand.Transaction = transaction;
            paymentCommand.CommandText = """
                INSERT INTO pagos (id_pedido, monto, metodo, estado, proveedor, moneda)
                VALUES (@order_id, @amount, @method, 'pendiente', @provider, 'CLP');
                """;
            paymentCommand.Parameters.AddWithValue("order_id", orderId);
            paymentCommand.Parameters.AddWithValue("amount", total);
            paymentCommand.Parameters.AddWithValue("method", paymentMethod);
            paymentCommand.Parameters.AddWithValue("provider", isMercadoPago ? "mercadopago" : "manual");
            await paymentCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        int? remainingPoints = null;
        if (loyaltyAccount is not null)
        {
            var redeemed = validatedRewards.Sum(x => x.PointsCost * x.Quantity);
            remainingPoints = loyaltyAccount.Points - redeemed;
            await using var pointsCommand = connection.CreateCommand(); pointsCommand.Transaction = transaction;
            pointsCommand.CommandText = """
                UPDATE cuentas_fidelizacion SET saldo_puntos=@balance,puntos_canjeados=puntos_canjeados+@redeemed,actualizado_en=NOW() WHERE id_cuenta=@account;
                INSERT INTO movimiento_puntos(id_cuenta,id_pedido,tipo,puntos,saldo_anterior,saldo_resultante,descripcion)
                VALUES(@account,@order,'canje',-@redeemed,@previous,@balance,'Canje realizado desde la aplicación');
                """;
            pointsCommand.Parameters.AddWithValue("balance",remainingPoints.Value); pointsCommand.Parameters.AddWithValue("redeemed",redeemed);
            pointsCommand.Parameters.AddWithValue("account",loyaltyAccount.AccountId); pointsCommand.Parameters.AddWithValue("order",orderId);
            pointsCommand.Parameters.AddWithValue("previous",loyaltyAccount.Points); await pointsCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var consume = new NpgsqlCommand("""
            UPDATE solicitudes_preparacion SET estado='convertida',id_pedido=@order,version=version+1 WHERE id_solicitud=@request;
            UPDATE pedidos SET observaciones=COALESCE(observaciones,'') || @wait WHERE id_pedido=@order;
            """, connection, transaction))
        {
            consume.Parameters.AddWithValue("order",orderId);
            consume.Parameters.AddWithValue("request",preparation.RequestId);
            consume.Parameters.AddWithValue("wait",$"\nTiempo de preparación aceptado: {preparation.MinMinutes}-{preparation.MaxMinutes} minutos desde confirmación de compra.");
            await consume.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new CreatedOrder(orderId, total, 0, 0, createdAt, remainingPoints, orderNumber, paymentPending);
    }

    public async Task<MercadoPagoCheckout?> GetMercadoPagoCheckoutAsync(
        Guid operationId,
        long customerId,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.id_pedido,p.numero_turno,
                   (p.subtotal-p.descuento+p.costo_envio) AS total,p.tipo_entrega,
                   c.id_preferencia,c.url_pago,
                   CASE
                     WHEN p.estado='cancelado' THEN 'cancelado'
                     WHEN EXISTS(SELECT 1 FROM pagos pg WHERE pg.id_pedido=p.id_pedido AND pg.proveedor='mercadopago' AND pg.estado='aprobado') THEN 'aprobado'
                     WHEN EXISTS(SELECT 1 FROM pagos pg WHERE pg.id_pedido=p.id_pedido AND pg.proveedor='mercadopago' AND pg.estado='reembolsado') THEN 'reembolsado'
                     WHEN EXISTS(SELECT 1 FROM pagos pg WHERE pg.id_pedido=p.id_pedido AND pg.proveedor='mercadopago' AND pg.estado='pendiente') THEN 'pendiente'
                     WHEN EXISTS(SELECT 1 FROM pagos pg WHERE pg.id_pedido=p.id_pedido AND pg.proveedor='mercadopago' AND pg.estado='rechazado') THEN 'rechazado'
                     WHEN EXISTS(SELECT 1 FROM pagos pg WHERE pg.id_pedido=p.id_pedido AND pg.proveedor='mercadopago' AND pg.estado='cancelado') THEN 'cancelado'
                     ELSE 'pendiente'
                   END AS estado
              FROM pedidos p
              JOIN checkouts c ON c.id_pedido=p.id_pedido
             WHERE p.id_operacion_cliente=@operation_id AND p.id_cliente=@customer_id
             LIMIT 1;
            """;
        command.Parameters.AddWithValue("operation_id", operationId);
        command.Parameters.AddWithValue("customer_id", customerId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new MercadoPagoCheckout(
            operationId,
            reader.GetInt64(0),
            reader.GetInt32(1),
            reader.GetDecimal(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6));
    }

    public async Task<MercadoPagoCheckout> SaveMercadoPagoCheckoutAsync(
        SaveMercadoPagoCheckout checkout,
        long customerId,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var operationLock = connection.CreateCommand())
        {
            operationLock.Transaction = transaction;
            operationLock.CommandText = "SELECT pg_advisory_xact_lock(hashtextextended(@id::text,0));";
            operationLock.Parameters.AddWithValue("id", checkout.OperationId);
            await operationLock.ExecuteNonQueryAsync(cancellationToken);
        }

        int orderNumber;
        decimal amount;
        string deliveryType;
        await using (var order = connection.CreateCommand())
        {
            order.Transaction = transaction;
            order.CommandText = """
                SELECT numero_turno,(subtotal-descuento+costo_envio),tipo_entrega
                  FROM pedidos
                 WHERE id_pedido=@order_id AND id_operacion_cliente=@operation_id
                   AND id_cliente=@customer_id AND estado='pendiente_pago'
                 FOR UPDATE;
                """;
            order.Parameters.AddWithValue("order_id", checkout.OrderId);
            order.Parameters.AddWithValue("operation_id", checkout.OperationId);
            order.Parameters.AddWithValue("customer_id", customerId);
            await using var reader = await order.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("El intento de pago no pertenece al cliente o ya no está pendiente.");
            orderNumber = reader.GetInt32(0);
            amount = reader.GetDecimal(1);
            deliveryType = reader.GetString(2);
        }
        if (amount != checkout.Amount)
            throw new InvalidOperationException("El monto de la preferencia no coincide con el pedido.");

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO checkouts(id_pedido,id_preferencia,referencia_comercio,url_pago,monto,moneda)
                VALUES(@order_id,@preference_id,@reference,@url,@amount,'CLP')
                ON CONFLICT (referencia_comercio) DO UPDATE
                    SET id_preferencia=EXCLUDED.id_preferencia,url_pago=EXCLUDED.url_pago
                WHERE checkouts.id_pedido=EXCLUDED.id_pedido AND checkouts.monto=EXCLUDED.monto;
                """;
            command.Parameters.AddWithValue("order_id", checkout.OrderId);
            command.Parameters.AddWithValue("preference_id", checkout.PreferenceId);
            command.Parameters.AddWithValue("reference", checkout.OperationId.ToString("D"));
            command.Parameters.AddWithValue("url", checkout.CheckoutUrl);
            command.Parameters.AddWithValue("amount", amount);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
                throw new InvalidOperationException("Ya existe otra preferencia para esta operación.");
        }
        await transaction.CommitAsync(cancellationToken);
        return new MercadoPagoCheckout(
            checkout.OperationId, checkout.OrderId, orderNumber, amount, deliveryType,
            checkout.PreferenceId, checkout.CheckoutUrl, "pendiente");
    }

    public async Task<bool> CancelMercadoPagoCheckoutAsync(
        Guid operationId,
        long customerId,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await using (var operationLock = connection.CreateCommand())
        {
            operationLock.Transaction = transaction;
            operationLock.CommandText = "SELECT pg_advisory_xact_lock(hashtextextended(@id::text,0));";
            operationLock.Parameters.AddWithValue("id", operationId);
            await operationLock.ExecuteNonQueryAsync(cancellationToken);
        }

        long orderId;
        string status;
        bool hasApprovedPayment;
        await using (var order = connection.CreateCommand())
        {
            order.Transaction = transaction;
            order.CommandText = """
                SELECT p.id_pedido,p.estado,
                       EXISTS(SELECT 1 FROM pagos pg
                               WHERE pg.id_pedido=p.id_pedido
                                 AND pg.proveedor='mercadopago' AND pg.estado='aprobado')
                  FROM pedidos p
                 WHERE p.id_operacion_cliente=@operation_id AND p.id_cliente=@customer_id
                 FOR UPDATE;
                """;
            order.Parameters.AddWithValue("operation_id", operationId);
            order.Parameters.AddWithValue("customer_id", customerId);
            await using var reader = await order.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return false;
            orderId = reader.GetInt64(0);
            status = reader.GetString(1);
            hasApprovedPayment = reader.GetBoolean(2);
        }

        if (status != "pendiente_pago" || hasApprovedPayment)
            throw new InvalidOperationException("El pedido ya fue pagado, cancelado o comenzó su preparación.");

        await SetAuditContextAsync(connection, transaction, null, "cliente", "Carrito pendiente cancelado por el cliente", cancellationToken);
        await using (var cancel = connection.CreateCommand())
        {
            cancel.Transaction = transaction;
            cancel.CommandText = """
                UPDATE pedidos SET estado='cancelado' WHERE id_pedido=@order_id AND estado='pendiente_pago';
                UPDATE pagos SET estado='cancelado',detalle_estado='Carrito pendiente cancelado por el cliente',actualizado_en=NOW()
                 WHERE id_pedido=@order_id AND proveedor='mercadopago' AND estado IN ('pendiente','rechazado');
                """;
            cancel.Parameters.AddWithValue("order_id", orderId);
            if (await cancel.ExecuteNonQueryAsync(cancellationToken) == 0)
                throw new InvalidOperationException("El carrito cambió de estado antes de poder cancelarlo.");
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task ProcessMercadoPagoPaymentAsync(
        ProcessMercadoPagoPayment notification,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        long eventId;
        await using (var eventCommand = connection.CreateCommand())
        {
            eventCommand.Transaction = transaction;
            eventCommand.CommandText = """
                INSERT INTO eventos_pagos(proveedor,id_evento_proveedor,tipo,id_recurso_proveedor)
                VALUES('mercadopago',@event_id,@type,@resource_id)
                ON CONFLICT (proveedor,id_evento_proveedor) DO NOTHING
                RETURNING id_evento;
                """;
            eventCommand.Parameters.AddWithValue("event_id", notification.EventId);
            eventCommand.Parameters.AddWithValue("type", notification.EventType);
            eventCommand.Parameters.AddWithValue("resource_id", notification.Payment.PaymentId);
            var inserted = await eventCommand.ExecuteScalarAsync(cancellationToken);
            if (inserted is null)
            {
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            eventId = Convert.ToInt64(inserted);
        }

        if (!Guid.TryParse(notification.Payment.ExternalReference, out var operationId))
        {
            await MarkPaymentEventErrorAsync(connection, transaction, eventId, "Referencia externa inválida.", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        long orderId;
        long checkoutId;
        decimal expectedAmount;
        await using (var checkoutCommand = connection.CreateCommand())
        {
            checkoutCommand.Transaction = transaction;
            checkoutCommand.CommandText = """
                SELECT c.id_checkout,c.id_pedido,c.monto
                  FROM checkouts c
                  JOIN pedidos p ON p.id_pedido=c.id_pedido
                 WHERE c.referencia_comercio=@reference AND p.id_operacion_cliente=@operation_id
                 FOR UPDATE OF c,p;
                """;
            checkoutCommand.Parameters.AddWithValue("reference", operationId.ToString("D"));
            checkoutCommand.Parameters.AddWithValue("operation_id", operationId);
            await using var reader = await checkoutCommand.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                await reader.DisposeAsync();
                await MarkPaymentEventErrorAsync(connection, transaction, eventId, "Checkout no encontrado.", cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            checkoutId = reader.GetInt64(0);
            orderId = reader.GetInt64(1);
            expectedAmount = reader.GetDecimal(2);
        }

        if (notification.Payment.Amount != expectedAmount ||
            !string.Equals(notification.Payment.Currency, "CLP", StringComparison.OrdinalIgnoreCase))
        {
            await MarkPaymentEventErrorAsync(connection, transaction, eventId, "Monto o moneda no coincide con el checkout.", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        var normalizedStatus = notification.Payment.Status.ToLowerInvariant() switch
        {
            "approved" => "aprobado",
            "rejected" => "rechazado",
            "cancelled" => "cancelado",
            "refunded" or "charged_back" => "reembolsado",
            _ => "pendiente"
        };
        long? paymentId = null;
        await using (var existingPayment = connection.CreateCommand())
        {
            existingPayment.Transaction = transaction;
            existingPayment.CommandText = """
                SELECT id_pago FROM pagos
                 WHERE proveedor='mercadopago' AND id_pago_proveedor=@provider_payment_id
                UNION ALL
                SELECT id_pago FROM pagos
                 WHERE id_pedido=@order_id AND proveedor='mercadopago'
                   AND id_pago_proveedor IS NULL AND estado='pendiente'
                 LIMIT 1;
                """;
            existingPayment.Parameters.AddWithValue("provider_payment_id", notification.Payment.PaymentId);
            existingPayment.Parameters.AddWithValue("order_id", orderId);
            var value = await existingPayment.ExecuteScalarAsync(cancellationToken);
            if (value is not null) paymentId = Convert.ToInt64(value);
        }

        if (paymentId is null)
        {
            await using var insertPayment = connection.CreateCommand();
            insertPayment.Transaction = transaction;
            insertPayment.CommandText = """
                INSERT INTO pagos(id_pedido,id_checkout,monto,metodo,estado,id_pago_proveedor,proveedor,moneda,estado_proveedor,detalle_estado,pagado_en)
                VALUES(@order_id,@checkout_id,@amount,'tarjeta',@status,@provider_id,'mercadopago','CLP',@provider_status,@detail,@paid_at)
                RETURNING id_pago;
                """;
            AddMercadoPagoPaymentParameters(insertPayment, notification.Payment, orderId, checkoutId, normalizedStatus);
            paymentId = Convert.ToInt64(await insertPayment.ExecuteScalarAsync(cancellationToken));
        }
        else
        {
            await using var updatePayment = connection.CreateCommand();
            updatePayment.Transaction = transaction;
            updatePayment.CommandText = """
                UPDATE pagos
                   SET id_checkout=@checkout_id,id_pago_proveedor=@provider_id,estado=@status,
                       estado_proveedor=@provider_status,detalle_estado=@detail,pagado_en=@paid_at,actualizado_en=NOW()
                 WHERE id_pago=@payment_id;
                """;
            AddMercadoPagoPaymentParameters(updatePayment, notification.Payment, orderId, checkoutId, normalizedStatus);
            updatePayment.Parameters.AddWithValue("payment_id", paymentId.Value);
            await updatePayment.ExecuteNonQueryAsync(cancellationToken);
        }

        if (normalizedStatus == "aprobado")
        {
            await SetAuditContextAsync(connection, transaction, null, "mercadopago", "Pago aprobado por Mercado Pago", cancellationToken);
            await using var approveOrder = connection.CreateCommand();
            approveOrder.Transaction = transaction;
            approveOrder.CommandText = "UPDATE pedidos SET estado='en_preparacion' WHERE id_pedido=@order_id AND estado='pendiente_pago';";
            approveOrder.Parameters.AddWithValue("order_id", orderId);
            await approveOrder.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var completeEvent = connection.CreateCommand())
        {
            completeEvent.Transaction = transaction;
            completeEvent.CommandText = """
                UPDATE eventos_pagos SET id_pago=@payment_id,estado_procesamiento='procesado',
                       intentos=intentos+1,procesado_en=NOW(),ultimo_error=NULL
                 WHERE id_evento=@event_id;
                """;
            completeEvent.Parameters.AddWithValue("payment_id", paymentId.Value);
            completeEvent.Parameters.AddWithValue("event_id", eventId);
            await completeEvent.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private static void AddMercadoPagoPaymentParameters(
        NpgsqlCommand command,
        MercadoPagoPayment payment,
        long orderId,
        long checkoutId,
        string normalizedStatus)
    {
        command.Parameters.AddWithValue("order_id", orderId);
        command.Parameters.AddWithValue("checkout_id", checkoutId);
        command.Parameters.AddWithValue("amount", payment.Amount);
        command.Parameters.AddWithValue("status", normalizedStatus);
        command.Parameters.AddWithValue("provider_id", payment.PaymentId);
        command.Parameters.AddWithValue("provider_status", payment.Status);
        var detail = payment.StatusDetail;
        if (detail?.Length > 100) detail = detail[..100];
        command.Parameters.Add("detail", NpgsqlDbType.Varchar).Value = (object?)detail ?? DBNull.Value;
        command.Parameters.Add("paid_at", NpgsqlDbType.TimestampTz).Value =
            normalizedStatus == "aprobado" ? payment.ApprovedAt ?? DateTimeOffset.UtcNow : DBNull.Value;
    }

    private static async Task MarkPaymentEventErrorAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        long eventId,
        string error,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE eventos_pagos SET estado_procesamiento='error',intentos=intentos+1,
                   ultimo_error=@error,procesado_en=NOW()
             WHERE id_evento=@event_id;
            """;
        command.Parameters.AddWithValue("event_id", eventId);
        command.Parameters.AddWithValue("error", error);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<CustomerLoyalty?> GetCustomerLoyaltyByPhoneAsync(string phone, CancellationToken cancellationToken)
    {
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.Length < 8) return null;
        var normalized = digits.Length > 9 ? digits[^9..] : digits;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        long customerId;
        string name;
        string storedPhone;
        int points;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT c.id_cliente, c.nombre, c.telefono,
                       COALESCE(cf.saldo_puntos, 0)
                  FROM clientes c
                  LEFT JOIN cuentas_fidelizacion cf
                    ON cf.id_cliente = c.id_cliente AND cf.estado = 'activa'
                 WHERE RIGHT(REGEXP_REPLACE(c.telefono, '\D', '', 'g'), 9) = @phone
                 ORDER BY c.creado_en
                 LIMIT 1;
                """;
            command.Parameters.AddWithValue("phone", normalized);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            customerId = reader.GetInt64(0);
            name = reader.GetString(1);
            storedPhone = reader.GetString(2);
            points = reader.GetInt32(3);
        }

        var rewards = new List<RewardCatalogItem>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT pc.id_producto_canje, p.id_producto, p.nombre_producto, p.descripcion,
                       pc.coste_puntos, pc.stock_disponible, pc.limite_por_pedido
                  FROM productos_canje pc
                  JOIN productos p ON p.id_producto = pc.id_producto
                 WHERE pc.activo = TRUE
                   AND pc.vigente_desde <= NOW()
                   AND (pc.vigente_hasta IS NULL OR pc.vigente_hasta > NOW())
                   AND (pc.stock_disponible IS NULL OR pc.stock_disponible > 0)
                   AND p.activo = TRUE AND p.disponible = TRUE
                   AND p.requiere_configuracion = FALSE
                 ORDER BY pc.coste_puntos, p.nombre_producto;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rewards.Add(new RewardCatalogItem(
                    reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt32(4),
                    reader.IsDBNull(5) ? null : reader.GetInt32(5),
                    reader.IsDBNull(6) ? null : reader.GetInt32(6)));
            }
        }

        return new CustomerLoyalty(customerId, name, storedPhone, points, rewards);
    }

    public async Task<CreatedOrder> CreateLocalOrderAsync(CreateLocalOrder command, long userId, CancellationToken cancellationToken)
    {
        var purchaseItems = command.Items ?? [];
        var rewardItems = (command.Rewards ?? [])
            .GroupBy(item => item.RewardProductId)
            .Select(group => new CreateRewardItem(group.Key, group.Sum(item => item.Quantity)))
            .ToList();
        var payments = command.Payments ?? [];
        if (command.PayLater && (payments.Count != 0 || command.IsOfflineSale || command.ClientOrderId is null))
            throw new ArgumentException("Para dejar por pagar debes quitar los pagos ingresados y tener conexión y número reservado.");
        if (purchaseItems.Count == 0 && rewardItems.Count == 0) throw new ArgumentException("El pedido debe contener al menos un producto.");
        if (purchaseItems.Count > 100) throw new ArgumentException("El pedido no puede contener más de 100 líneas.");
        if (rewardItems.Count > 20) throw new ArgumentException("El pedido no puede contener más de 20 líneas de canje.");
        if (payments.Count > 10) throw new ArgumentException("El pedido no puede contener más de 10 pagos.");
        if (purchaseItems.Any(item => item.Quantity is <= 0 or > 100) || rewardItems.Any(item => item.Quantity is <= 0 or > 100))
            throw new ArgumentException("Cada cantidad debe estar entre 1 y 100.");
        if (payments.Any(payment => payment.Amount <= 0)) throw new ArgumentException("Los pagos deben ser mayores que cero.");
        if (payments.Any(payment => string.IsNullOrWhiteSpace(payment.Method))) throw new ArgumentException("Cada pago debe indicar un método.");
        if (rewardItems.Count > 0 && command.CustomerId is null) throw new ArgumentException("Selecciona un cliente para canjear puntos.");
        if (command.IsOfflineSale && command.ClientOrderId is null)
            throw new ArgumentException("Una venta offline debe incluir su identificador de operación.");
        if (command.ClientOrderId == Guid.Empty)
            throw new ArgumentException("El identificador de compra no puede estar vacío.");
        if (command.IsOfflineSale && rewardItems.Count > 0)
            throw new ArgumentException("Los canjes de puntos no se pueden registrar offline.");
        if (command.IsOfflineSale && purchaseItems.Any(item => item.UnitPrice is null or < 0 or > 10_000_000))
            throw new ArgumentException("Cada producto de una venta offline debe incluir un precio válido.");
        var deliveryType = command.DeliveryType?.Trim().ToLowerInvariant() switch
        {
            null or "" or "retiro" => "retiro",
            "delivery" => "delivery",
            _ => throw new ArgumentException("El tipo de entrega debe ser retiro o delivery.")
        };
        LocalDeliveryDetails? delivery = null;
        if (deliveryType == "delivery")
        {
            delivery = command.Delivery
                ?? throw new ArgumentException("La dirección y el teléfono son obligatorios para delivery.");
            if (string.IsNullOrWhiteSpace(delivery.Address) || delivery.Address.Trim().Length < 5)
                throw new ArgumentException("Ingresa una dirección válida para el delivery.");
            if (delivery.Address.Trim().Length > 150)
                throw new ArgumentException("La dirección no puede superar 150 caracteres.");
            if (delivery.Name is not null && (string.IsNullOrWhiteSpace(delivery.Name) || delivery.Name.Trim().Length > 150))
                throw new ArgumentException("Ingresa un nombre de cliente de entre 1 y 150 caracteres.");
        }
        var contactPhone = OrderContactRules.NormalizePhone(delivery?.Phone ?? command.ContactPhone,
            allowShortReference: delivery is null);
        var contactName = OrderContactRules.NormalizeName(delivery?.Name ?? command.ContactName);
        if (deliveryType == "delivery" && contactPhone is null)
            throw new ArgumentException("Ingresa un teléfono válido para el delivery.");
        var localDeliveryAddress = delivery is null
            ? (Street: string.Empty, Number: string.Empty)
            : SplitLocalDeliveryAddress(delivery.Address);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await SetAuditContextAsync(connection, transaction, userId, "caja", null, cancellationToken);

        if (command.ClientOrderId is Guid clientOrderId)
        {
            await using (var lockCommand = connection.CreateCommand())
            {
                lockCommand.Transaction = transaction;
                lockCommand.CommandText = "SELECT pg_advisory_xact_lock(hashtextextended(@client_order_id::text, 0));";
                lockCommand.Parameters.AddWithValue("client_order_id", clientOrderId);
                await lockCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            var existingOrder = await GetCreatedOrderByClientIdAsync(
                connection, transaction, clientOrderId, cancellationToken);
            if (existingOrder is not null)
            {
                if(existingOrder.PaymentPending!=command.PayLater)
                    throw new ArgumentException("El pedido ya está guardado con otro estado de pago. Ábrelo desde Pedidos para continuar.");
                await using var existingState=new NpgsqlCommand("SELECT estado FROM pedidos WHERE id_pedido=@id",connection,transaction);
                existingState.Parameters.AddWithValue("id",existingOrder.OrderId);
                if((string?)await existingState.ExecuteScalarAsync(cancellationToken)=="cancelado")
                    throw new ArgumentException("El pedido ya fue cancelado. Inicia uno nuevo.");
                await transaction.CommitAsync(cancellationToken);
                return existingOrder;
            }
        }

        var shiftId = await GetOpenShiftIdAsync(connection, transaction, cancellationToken)
            ?? throw new ArgumentException("No hay un turno de caja abierto. Inicia el turno antes de crear pedidos.");

        if (command.ClientOrderId is Guid reservedOperation)
            await ReadCheckoutReservationAsync(connection, transaction, reservedOperation, userId, shiftId, cancellationToken);

        var validatedItems = new List<ValidatedItem>();
        foreach (var item in purchaseItems)
        {
            validatedItems.Add(await ValidateItemAsync(
                connection, transaction, item, command.IsOfflineSale, cancellationToken));
        }

        if (command.CustomerId is not null && !await CustomerExistsAsync(connection, transaction, command.CustomerId.Value, cancellationToken))
            throw new ArgumentException("El cliente seleccionado no existe.");

        LoyaltyAccount? loyaltyAccount = null;
        var validatedRewards = new List<ValidatedReward>();
        if (rewardItems.Count > 0)
        {
            loyaltyAccount = await LockLoyaltyAccountAsync(connection, transaction, command.CustomerId!.Value, cancellationToken)
                ?? throw new ArgumentException("El cliente no tiene una cuenta de puntos activa.");
            foreach (var reward in rewardItems)
                validatedRewards.Add(await ValidateRewardAsync(connection, transaction, reward, cancellationToken));
            var requiredPoints = validatedRewards.Sum(reward => reward.PointsCost * reward.Quantity);
            if (requiredPoints > loyaltyAccount.Points) throw new ArgumentException("El cliente no tiene puntos suficientes para este canje.");
        }

        var subtotal = validatedItems.Sum(item => item.UnitPrice * item.Quantity);
        var shippingCost = delivery is null ? 0 : KameronSushi.Shared.DeliveryZones.GetFee(delivery.Zone);
        var total = subtotal + shippingCost;
        var normalizedPayments = payments
            .Select(payment => new NormalizedPayment(NormalizePaymentMethod(payment.Method), payment.Amount))
            .ToList();
        var paid = normalizedPayments.Sum(payment => payment.Amount);
        if (!command.PayLater && total > 0 && normalizedPayments.Count == 0) throw new ArgumentException("El pedido debe contener al menos un pago.");
        if (!command.PayLater && paid < total) throw new ArgumentException("El monto pagado es menor que el total del pedido.");
        var cashPaid = normalizedPayments.Where(payment => payment.Method == "efectivo").Sum(payment => payment.Amount);
        if (paid - total > cashPaid)
        {
            throw new ArgumentException("Los pagos electrónicos no pueden generar vuelto.");
        }

        if (command.PayLater && total <= 0) throw new ArgumentException("El pedido no tiene un importe por pagar.");

        long orderId;
        int orderNumber;
        DateTimeOffset createdAt;
        await using (var orderCommand = connection.CreateCommand())
        {
            orderCommand.Transaction = transaction;
            orderCommand.CommandText = """
                INSERT INTO pedidos
                    (id_cliente, id_turno, estado, subtotal, descuento, tipo_entrega, canal_origen,
                     costo_envio, id_operacion_cliente, telefono_contacto, nombre_contacto, pago_pendiente, es_prueba)
                VALUES
                    (@customer_id, @shift_id, 'en_preparacion', @subtotal, 0, @delivery_type, 'local',
                     @shipping_cost, @client_order_id, @contact_phone, @contact_name, @pay_later,
                     (SELECT es_prueba FROM turnos WHERE id_turno = @shift_id))
                RETURNING id_pedido, numero_turno, creado_en;
                """;
            orderCommand.Parameters.AddWithValue("pay_later", command.PayLater);
            orderCommand.Parameters.AddWithValue("subtotal", subtotal);
            orderCommand.Parameters.AddWithValue("shipping_cost", shippingCost);
            orderCommand.Parameters.AddWithValue("shift_id", shiftId);
            orderCommand.Parameters.AddWithValue("delivery_type", deliveryType);
            orderCommand.Parameters.Add("customer_id", NpgsqlDbType.Bigint).Value = (object?)command.CustomerId ?? DBNull.Value;
            orderCommand.Parameters.Add("client_order_id", NpgsqlDbType.Uuid).Value =
                (object?)command.ClientOrderId ?? DBNull.Value;
            orderCommand.Parameters.Add("contact_phone", NpgsqlDbType.Varchar).Value =
                (object?)contactPhone ?? DBNull.Value;
            orderCommand.Parameters.Add("contact_name", NpgsqlDbType.Varchar).Value = (object?)contactName ?? DBNull.Value;
            await using var reader = await orderCommand.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            orderId = reader.GetInt64(0);
            orderNumber = reader.GetInt32(1);
            createdAt = reader.GetFieldValue<DateTimeOffset>(2);
        }

        if (delivery is not null)
        {
            await using var deliveryCommand = connection.CreateCommand();
            deliveryCommand.Transaction = transaction;
            deliveryCommand.CommandText = """
                INSERT INTO entregas_pedido
                    (id_pedido, nombre_receptor, telefono_receptor, calle, numero, comuna, referencia)
                VALUES
                    (@order_id,
                     COALESCE(@recipient_name, (SELECT nombre FROM clientes WHERE id_cliente = @customer_id), 'Cliente caja'),
                     @phone, @street, @number, 'La Serena', @zone);
                """;
            deliveryCommand.Parameters.AddWithValue("order_id", orderId);
            deliveryCommand.Parameters.Add("recipient_name", NpgsqlDbType.Varchar).Value =
                (object?)delivery.Name?.Trim() ?? DBNull.Value;
            deliveryCommand.Parameters.Add("customer_id", NpgsqlDbType.Bigint).Value =
                (object?)command.CustomerId ?? DBNull.Value;
            deliveryCommand.Parameters.AddWithValue("phone", contactPhone!);
            deliveryCommand.Parameters.AddWithValue("zone", $"Zona: {delivery.Zone}");
            deliveryCommand.Parameters.AddWithValue("street", localDeliveryAddress.Street);
            deliveryCommand.Parameters.AddWithValue("number", localDeliveryAddress.Number);
            await deliveryCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var item in validatedItems)
        {
            long detailId;
            await using (var detailCommand = connection.CreateCommand())
            {
                detailCommand.Transaction = transaction;
                detailCommand.CommandText = """
                    INSERT INTO detalle_pedidos
                        (id_pedido, id_producto, nombre_producto, cantidad, precio_unitario, observaciones)
                    VALUES (@order_id, @product_id, @name, @quantity, @unit_price, @details)
                    RETURNING id_detalle;
                    """;
                detailCommand.Parameters.AddWithValue("order_id", orderId);
                detailCommand.Parameters.AddWithValue("product_id", item.ProductId);
                detailCommand.Parameters.AddWithValue("name", item.Name);
                detailCommand.Parameters.AddWithValue("quantity", item.Quantity);
                detailCommand.Parameters.AddWithValue("unit_price", item.UnitPrice);
                detailCommand.Parameters.Add("details", NpgsqlDbType.Text).Value = (object?)item.Details ?? DBNull.Value;
                detailId = Convert.ToInt64(await detailCommand.ExecuteScalarAsync(cancellationToken));
            }

            if (!item.RequiresConfiguration) continue;

            await using var configurationCommand = connection.CreateCommand();
            configurationCommand.Transaction = transaction;
            configurationCommand.CommandText = """
                INSERT INTO configuracion_roll_pedido
                    (id_detalle, id_opcion_roll, id_producto_envoltura, id_salsa, configuracion_snapshot)
                VALUES (@detail_id, @option_id, @wrapper_id, @sauce_id, @snapshot);
                """;
            configurationCommand.Parameters.AddWithValue("detail_id", detailId);
            configurationCommand.Parameters.AddWithValue("option_id", item.OptionId!.Value);
            configurationCommand.Parameters.AddWithValue("wrapper_id", item.ProductWrapperId!.Value);
            configurationCommand.Parameters.AddWithValue("sauce_id", item.SauceId!.Value);
            configurationCommand.Parameters.AddWithValue("snapshot", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(new
            {
                opcion = item.OptionNumber,
                ingredientes = item.Ingredients,
                envoltura = item.WrapperName,
                salsa = item.SauceName
            }));
            await configurationCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var reward in validatedRewards)
        {
            await using var detailCommand = connection.CreateCommand();
            detailCommand.Transaction = transaction;
            detailCommand.CommandText = """
                INSERT INTO detalle_pedidos
                    (id_pedido, id_producto, nombre_producto, cantidad, precio_unitario,
                     puntos_unitarios, tipo_item, observaciones)
                VALUES (@order_id, @product_id, @name, @quantity, 0,
                        @points, 'canje', 'Producto canjeado con puntos');

                UPDATE productos_canje
                   SET stock_disponible = CASE
                           WHEN stock_disponible IS NULL THEN NULL
                           ELSE stock_disponible - @quantity
                       END,
                       actualizado_en = NOW()
                 WHERE id_producto_canje = @reward_id;
                """;
            detailCommand.Parameters.AddWithValue("order_id", orderId);
            detailCommand.Parameters.AddWithValue("product_id", reward.ProductId);
            detailCommand.Parameters.AddWithValue("name", reward.Name);
            detailCommand.Parameters.AddWithValue("quantity", reward.Quantity);
            detailCommand.Parameters.AddWithValue("points", reward.PointsCost);
            detailCommand.Parameters.AddWithValue("reward_id", reward.RewardProductId);
            await detailCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var payment in normalizedPayments)
        {
            await using var paymentCommand = connection.CreateCommand();
            paymentCommand.Transaction = transaction;
            paymentCommand.CommandText = """
                INSERT INTO pagos
                    (id_pedido, monto, metodo, estado, pagado_en, proveedor, moneda)
                VALUES (@order_id, @amount, @method, 'aprobado', NOW(), 'manual', 'CLP');
                """;
            paymentCommand.Parameters.AddWithValue("order_id", orderId);
            paymentCommand.Parameters.AddWithValue("amount", payment.Amount);
            paymentCommand.Parameters.AddWithValue("method", payment.Method);
            await paymentCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        int? remainingPoints = null;
        if (loyaltyAccount is not null)
        {
            var redeemedPoints = validatedRewards.Sum(reward => reward.PointsCost * reward.Quantity);
            remainingPoints = loyaltyAccount.Points - redeemedPoints;
            await using var pointsCommand = connection.CreateCommand();
            pointsCommand.Transaction = transaction;
            pointsCommand.CommandText = """
                UPDATE cuentas_fidelizacion
                   SET saldo_puntos = @new_balance,
                       puntos_canjeados = puntos_canjeados + @redeemed,
                       actualizado_en = NOW()
                 WHERE id_cuenta = @account_id;

                INSERT INTO movimiento_puntos
                    (id_cuenta, id_pedido, tipo, puntos, saldo_anterior, saldo_resultante, descripcion)
                VALUES (@account_id, @order_id, 'canje', -@redeemed, @previous_balance,
                        @new_balance, 'Canje realizado en caja');
                """;
            pointsCommand.Parameters.AddWithValue("new_balance", remainingPoints.Value);
            pointsCommand.Parameters.AddWithValue("redeemed", redeemedPoints);
            pointsCommand.Parameters.AddWithValue("account_id", loyaltyAccount.AccountId);
            pointsCommand.Parameters.AddWithValue("order_id", orderId);
            pointsCommand.Parameters.AddWithValue("previous_balance", loyaltyAccount.Points);
            await pointsCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new CreatedOrder(orderId, total, paid, Math.Max(paid - total, 0), createdAt, remainingPoints, orderNumber, command.PayLater);
    }

    private static async Task<CreatedOrder?> GetCreatedOrderByClientIdAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid clientOrderId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT p.id_pedido, p.total,
                   COALESCE(SUM(pg.monto) FILTER (WHERE pg.estado = 'aprobado'), 0) AS pagado,
                   p.creado_en, cf.saldo_puntos, p.numero_turno, p.pago_pendiente
              FROM pedidos p
              LEFT JOIN pagos pg ON pg.id_pedido = p.id_pedido
              LEFT JOIN cuentas_fidelizacion cf ON cf.id_cliente = p.id_cliente
             WHERE p.id_operacion_cliente = @client_order_id
             GROUP BY p.id_pedido, cf.saldo_puntos;
            """;
        command.Parameters.AddWithValue("client_order_id", clientOrderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var total = reader.GetDecimal(1);
        var paid = reader.GetDecimal(2);
        return new CreatedOrder(
            reader.GetInt64(0), total, paid, Math.Max(paid - total, 0),
            reader.GetFieldValue<DateTimeOffset>(3), reader.IsDBNull(4) ? null : reader.GetInt32(4),
            reader.IsDBNull(5) ? null : reader.GetInt32(5), reader.GetBoolean(6));
    }

    public async Task<IReadOnlyList<PosOrderSummary>> GetOrdersAsync(
        string? status,
        int limit,
        long? shiftId,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT p.id_pedido, p.estado, p.tipo_entrega, p.canal_origen, p.total,
                   COALESCE(SUM(d.cantidad), 0)::integer AS cantidad_items,
                   COALESCE(e.nombre_receptor, p.nombre_contacto, c.nombre), p.creado_en, p.numero_turno, p.pago_pendiente
              FROM pedidos p
              LEFT JOIN clientes c ON c.id_cliente = p.id_cliente
              LEFT JOIN entregas_pedido e ON e.id_pedido = p.id_pedido
              LEFT JOIN detalle_pedidos d ON d.id_pedido = p.id_pedido
             WHERE (@status IS NULL OR p.estado = @status)
               AND (@shift_id IS NULL OR p.id_turno = @shift_id)
             GROUP BY p.id_pedido, c.nombre, e.nombre_receptor
             ORDER BY p.creado_en DESC
             LIMIT @limit;
            """);
        command.Parameters.Add("status", NpgsqlDbType.Varchar).Value = (object?)status ?? DBNull.Value;
        command.Parameters.Add("shift_id", NpgsqlDbType.Bigint).Value = (object?)shiftId ?? DBNull.Value;
        command.Parameters.AddWithValue("limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var orders = new List<PosOrderSummary>();
        while (await reader.ReadAsync(cancellationToken))
        {
            orders.Add(new PosOrderSummary(
                reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetDecimal(4), reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetFieldValue<DateTimeOffset>(7), reader.IsDBNull(8) ? null : reader.GetInt32(8), reader.GetBoolean(9)));
        }
        return orders;
    }

    public async Task<PosOrderDetails?> GetOrderAsync(long orderId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        PosOrderHeader? header;
        bool paymentPending;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT p.id_pedido, p.estado, p.tipo_entrega, p.canal_origen,
                       p.subtotal, p.descuento, p.costo_envio, p.total, p.observaciones,
                       COALESCE(e.nombre_receptor, p.nombre_contacto, c.nombre), COALESCE(e.telefono_receptor, c.telefono), p.telefono_contacto,
                       CASE WHEN e.id_entrega IS NULL THEN NULL ELSE
                           CONCAT_WS(', ', CONCAT_WS(' ', e.calle, e.numero), e.comuna, NULLIF(e.referencia, ''))
                       END,
                       p.creado_en, p.numero_turno, p.pago_pendiente
                  FROM pedidos p
                  LEFT JOIN clientes c ON c.id_cliente = p.id_cliente
                  LEFT JOIN entregas_pedido e ON e.id_pedido = p.id_pedido
                 WHERE p.id_pedido = @order_id;
                """;
            command.Parameters.AddWithValue("order_id", orderId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            paymentPending = reader.GetBoolean(15);
            header = new PosOrderHeader(
                reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetDecimal(4), reader.GetDecimal(5), reader.GetDecimal(6), reader.GetDecimal(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.GetFieldValue<DateTimeOffset>(13),
                reader.IsDBNull(14) ? null : reader.GetInt32(14));
        }

        var items = new List<PosOrderItem>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT id_detalle, id_producto, nombre_producto, cantidad,
                       precio_unitario, subtotal, observaciones
                  FROM detalle_pedidos
                 WHERE id_pedido = @order_id
                 ORDER BY id_detalle;
                """;
            command.Parameters.AddWithValue("order_id", orderId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(new PosOrderItem(
                    reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetInt32(3),
                    reader.GetDecimal(4), reader.GetDecimal(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
            }
        }

        var payments = new List<PosOrderPayment>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT p.id_pago, p.metodo, p.estado, p.monto, p.creado_en, p.pagado_en,
                       p.proveedor,
                       COALESCE(SUM(r.monto) FILTER (WHERE r.estado='procesado'), 0)
                  FROM pagos p
                  LEFT JOIN reembolsos_pago r ON r.id_pago=p.id_pago
                 WHERE p.id_pedido = @order_id
                 GROUP BY p.id_pago
                 ORDER BY p.creado_en, p.id_pago;
                """;
            command.Parameters.AddWithValue("order_id", orderId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                payments.Add(new PosOrderPayment(
                    reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetDecimal(3),
                    reader.GetFieldValue<DateTimeOffset>(4),
                    reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
                    reader.GetString(6), reader.GetDecimal(7)));
            }
        }

        return new PosOrderDetails(
            header.Id, header.Status, header.DeliveryType, header.Channel,
            header.Subtotal, header.Discount, header.ShippingCost, header.Total,
            header.Notes, header.CustomerName, header.CustomerPhone, header.ContactPhone, header.DeliveryAddress, header.CreatedAt,
            items, payments, header.OrderNumber, paymentPending);
    }

    public async Task<IReadOnlyList<OrderStateChange>> GetOrderHistoryAsync(long orderId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT h.id_cambio,h.estado_anterior,h.estado_nuevo,h.motivo,h.origen,
                   h.id_usuario,u.nombre,h.cambiado_en
              FROM historial_estados_pedido h
              LEFT JOIN usuarios u ON u.id_usuario=h.id_usuario
             WHERE h.id_pedido=@order_id
             ORDER BY h.cambiado_en,h.id_cambio;
            """);
        command.Parameters.AddWithValue("order_id", orderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var history = new List<OrderStateChange>();
        while (await reader.ReadAsync(cancellationToken))
        {
            history.Add(new OrderStateChange(
                reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetInt64(5), reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetFieldValue<DateTimeOffset>(7)));
        }
        return history;
    }

    public async Task<bool> CancelOrderAsync(long orderId, string reason, long userId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("El motivo de cancelación es obligatorio.");
        var normalizedReason = reason.Trim();
        if (normalizedReason.Length > 500) throw new ArgumentException("El motivo no puede superar 500 caracteres.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        string? status;
        bool unpaid;
        long? customerId;
        await using (var lockCommand = connection.CreateCommand())
        {
            lockCommand.Transaction = transaction;
            lockCommand.CommandText = "SELECT estado,id_cliente,pago_pendiente FROM pedidos WHERE id_pedido=@id FOR UPDATE;";
            lockCommand.Parameters.AddWithValue("id", orderId);
            await using var reader = await lockCommand.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return false;
            status = reader.GetString(0);
            unpaid = reader.GetBoolean(2);
            customerId = reader.IsDBNull(1) ? null : reader.GetInt64(1);
        }
        if (status=="cancelado" || (!unpaid && status is "listo" or "en_reparto" or "entregado"))
            throw new InvalidOperationException($"Un pedido en estado '{status}' no se puede cancelar.");

        await using (var paidOnline = connection.CreateCommand())
        {
            paidOnline.Transaction = transaction;
            paidOnline.CommandText = "SELECT EXISTS(SELECT 1 FROM pagos WHERE id_pedido=@id AND proveedor='mercadopago' AND estado='aprobado');";
            paidOnline.Parameters.AddWithValue("id", orderId);
            if (Convert.ToBoolean(await paidOnline.ExecuteScalarAsync(cancellationToken)))
                throw new InvalidOperationException("Este pedido ya fue pagado en Mercado Pago. Reembolsa el pago antes de cancelar el pedido.");
        }

        await SetAuditContextAsync(connection, transaction, userId, "caja", normalizedReason, cancellationToken);
        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE pedidos SET estado='cancelado' WHERE id_pedido=@id;
                UPDATE pagos SET estado='cancelado',detalle_estado=@reason,actualizado_en=NOW()
                 WHERE id_pedido=@id AND estado IN ('pendiente','aprobado');
                """;
            update.Parameters.AddWithValue("id", orderId);
            update.Parameters.AddWithValue("reason", normalizedReason);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        var redeemedPoints = 0;
        await using (var points = connection.CreateCommand())
        {
            points.Transaction = transaction;
            points.CommandText = "SELECT COALESCE(SUM(cantidad*puntos_unitarios),0)::int FROM detalle_pedidos WHERE id_pedido=@id AND tipo_item='canje';";
            points.Parameters.AddWithValue("id", orderId);
            redeemedPoints = Convert.ToInt32(await points.ExecuteScalarAsync(cancellationToken));
        }
        if (redeemedPoints > 0 && customerId is not null)
        {
            await using var reversal = connection.CreateCommand();
            reversal.Transaction = transaction;
            reversal.CommandText = """
                WITH cuenta AS (
                    SELECT id_cuenta,saldo_puntos FROM cuentas_fidelizacion
                     WHERE id_cliente=@customer_id FOR UPDATE
                ), actualizada AS (
                    UPDATE cuentas_fidelizacion cf
                       SET saldo_puntos=cf.saldo_puntos+@points,
                           puntos_canjeados=GREATEST(cf.puntos_canjeados-@points,0),actualizado_en=NOW()
                      FROM cuenta c WHERE cf.id_cuenta=c.id_cuenta
                    RETURNING cf.id_cuenta,c.saldo_puntos AS anterior,cf.saldo_puntos AS resultante
                )
                INSERT INTO movimiento_puntos(id_cuenta,id_pedido,tipo,puntos,saldo_anterior,saldo_resultante,descripcion)
                SELECT id_cuenta,@order_id,'reversion',@points,anterior,resultante,@description FROM actualizada;

                UPDATE productos_canje pc
                   SET stock_disponible=CASE WHEN pc.stock_disponible IS NULL THEN NULL ELSE pc.stock_disponible+x.cantidad END,
                       actualizado_en=NOW()
                  FROM (SELECT id_producto,SUM(cantidad)::int cantidad FROM detalle_pedidos
                         WHERE id_pedido=@order_id AND tipo_item='canje' GROUP BY id_producto) x
                 WHERE pc.id_producto=x.id_producto;
                """;
            reversal.Parameters.AddWithValue("customer_id", customerId.Value);
            reversal.Parameters.AddWithValue("points", redeemedPoints);
            reversal.Parameters.AddWithValue("order_id", orderId);
            reversal.Parameters.AddWithValue("description", $"Reversión por cancelación: {normalizedReason}");
            await reversal.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<MercadoPagoRefundPreparation?> PrepareMercadoPagoRefundAsync(
        long orderId, RefundOrder request, long userId, CancellationToken cancellationToken)
    {
        if (request.RequestId == Guid.Empty) throw new ArgumentException("La identificación de la solicitud es obligatoria.");
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new ArgumentException("El motivo del reembolso es obligatorio.");
        var reason = request.Reason.Trim();
        if (reason.Length > 500) throw new ArgumentException("El motivo no puede superar 500 caracteres.");
        if (request.Amount is <= 0 || request.Amount is not null && decimal.Truncate(request.Amount.Value) != request.Amount.Value)
            throw new ArgumentException("El monto debe ser un número entero positivo.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        long paymentId;
        decimal paidAmount;
        string providerOrderId;
        string paymentStatus;
        await using (var paymentCommand = connection.CreateCommand())
        {
            paymentCommand.Transaction = transaction;
            paymentCommand.CommandText = """
                SELECT id_pago,monto,id_pago_proveedor,estado
                  FROM pagos
                 WHERE id_pedido=@order_id AND proveedor='mercadopago'
                 ORDER BY id_pago DESC LIMIT 1 FOR UPDATE;
                """;
            paymentCommand.Parameters.AddWithValue("order_id", orderId);
            await using var reader = await paymentCommand.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            paymentId = reader.GetInt64(0);
            paidAmount = reader.GetDecimal(1);
            providerOrderId = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            paymentStatus = reader.GetString(3);
        }
        if (string.IsNullOrWhiteSpace(providerOrderId))
            throw new InvalidOperationException("El pago no tiene la orden de Mercado Pago necesaria para reembolsar.");
        if (paymentStatus != "aprobado")
            throw new InvalidOperationException($"El pago está '{paymentStatus}' y no se puede reembolsar.");

        await using (var existingCommand = connection.CreateCommand())
        {
            existingCommand.Transaction = transaction;
            existingCommand.CommandText = "SELECT id_pago,monto FROM reembolsos_pago WHERE id_solicitud=@request_id;";
            existingCommand.Parameters.AddWithValue("request_id", request.RequestId);
            await using var reader = await existingCommand.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                if (reader.GetInt64(0) != paymentId)
                    throw new InvalidOperationException("La identificación de reembolso ya se usó para otro pago.");
                var existingAmount = reader.GetDecimal(1);
                await transaction.CommitAsync(cancellationToken);
                return new MercadoPagoRefundPreparation(request.RequestId, paymentId, providerOrderId,
                    existingAmount, existingAmount == paidAmount);
            }
        }

        decimal refunded;
        await using (var totalCommand = connection.CreateCommand())
        {
            totalCommand.Transaction = transaction;
            totalCommand.CommandText = "SELECT COALESCE(SUM(monto),0) FROM reembolsos_pago WHERE id_pago=@payment AND estado='procesado';";
            totalCommand.Parameters.AddWithValue("payment", paymentId);
            refunded = Convert.ToDecimal(await totalCommand.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        }
        var remaining = paidAmount - refunded;
        if (remaining <= 0) throw new InvalidOperationException("El pago ya fue reembolsado completamente.");

        await using (var pendingCommand = connection.CreateCommand())
        {
            pendingCommand.Transaction = transaction;
            pendingCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM reembolsos_pago WHERE id_pago=@payment AND estado='solicitado');";
            pendingCommand.Parameters.AddWithValue("payment", paymentId);
            if (Convert.ToBoolean(await pendingCommand.ExecuteScalarAsync(cancellationToken)))
                throw new InvalidOperationException("Ya existe un reembolso en proceso para este pago.");
        }

        var amount = request.Amount ?? remaining;
        if (amount > remaining)
            throw new ArgumentException($"El máximo reembolsable es {remaining.ToString("C0", CultureInfo.GetCultureInfo("es-CL"))}.");
        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO reembolsos_pago(id_solicitud,id_pago,monto,motivo,id_usuario)
                VALUES(@request_id,@payment,@amount,@reason,@user_id);
                """;
            insert.Parameters.AddWithValue("request_id", request.RequestId);
            insert.Parameters.AddWithValue("payment", paymentId);
            insert.Parameters.AddWithValue("amount", amount);
            insert.Parameters.AddWithValue("reason", reason);
            insert.Parameters.AddWithValue("user_id", userId);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new MercadoPagoRefundPreparation(
            request.RequestId, paymentId, providerOrderId, amount, refunded == 0 && amount == paidAmount);
    }

    public async Task<PaymentRefund> CompleteMercadoPagoRefundAsync(
        Guid requestId, MercadoPagoRefund refund, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        long paymentId;
        decimal requestedAmount;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT id_pago,monto FROM reembolsos_pago WHERE id_solicitud=@id FOR UPDATE;";
            command.Parameters.AddWithValue("id", requestId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) throw new InvalidOperationException("No existe la solicitud de reembolso.");
            paymentId = reader.GetInt64(0);
            requestedAmount = reader.GetDecimal(1);
        }
        if (refund.Amount != requestedAmount)
            throw new InvalidOperationException("Mercado Pago devolvió un monto distinto al solicitado; se requiere revisión manual.");

        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE reembolsos_pago
                   SET estado='procesado',id_reembolso_proveedor=@refund_id,
                       id_transaccion_proveedor=@transaction_id,estado_proveedor=@provider_status,
                       ultimo_error=NULL,completado_en=NOW(),actualizado_en=NOW()
                 WHERE id_solicitud=@id;
                UPDATE pagos p
                   SET estado=CASE WHEN totals.refunded >= p.monto THEN 'reembolsado' ELSE 'aprobado' END,
                       estado_proveedor=CASE WHEN totals.refunded >= p.monto THEN 'refunded' ELSE 'partially_refunded' END,
                       detalle_estado=CASE WHEN totals.refunded >= p.monto THEN 'Reembolso total' ELSE 'Reembolso parcial' END,
                       actualizado_en=NOW()
                  FROM (SELECT id_pago,SUM(monto) FILTER(WHERE estado='procesado') AS refunded
                          FROM reembolsos_pago WHERE id_pago=@payment GROUP BY id_pago) totals
                 WHERE p.id_pago=totals.id_pago;
                """;
            update.Parameters.AddWithValue("id", requestId);
            update.Parameters.AddWithValue("payment", paymentId);
            update.Parameters.AddWithValue("refund_id", refund.RefundId);
            update.Parameters.AddWithValue("transaction_id", refund.TransactionId);
            update.Parameters.AddWithValue("provider_status", refund.Status);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        PaymentRefund result;
        await using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = """
                SELECT id_solicitud,id_pago,monto,motivo,estado,id_reembolso_proveedor,solicitado_en,completado_en
                  FROM reembolsos_pago WHERE id_solicitud=@id;
                """;
            read.Parameters.AddWithValue("id", requestId);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            result = new PaymentRefund(
                reader.GetGuid(0), reader.GetInt64(1), reader.GetDecimal(2), reader.GetString(3),
                reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetFieldValue<DateTimeOffset>(6), reader.GetFieldValue<DateTimeOffset>(7));
        }
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task MarkMercadoPagoRefundFailedAsync(
        Guid requestId, string error, CancellationToken cancellationToken)
    {
        var safeError = string.IsNullOrWhiteSpace(error) ? "Error no especificado" : error.Trim();
        if (safeError.Length > 2000) safeError = safeError[..2000];
        await using var command = dataSource.CreateCommand("""
            UPDATE reembolsos_pago
               SET ultimo_error=@error,actualizado_en=NOW()
             WHERE id_solicitud=@id AND estado='solicitado';
            """);
        command.Parameters.AddWithValue("id", requestId);
        command.Parameters.AddWithValue("error", safeError);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<KitchenOrderSummary>> GetKitchenOrdersAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT p.id_pedido, p.estado, p.tipo_entrega,
                   COALESCE(cocina.iniciado_en, p.creado_en) AS iniciado_en,
                   d.cantidad, d.nombre_producto, d.observaciones, p.numero_turno
              FROM pedidos p
              JOIN detalle_pedidos d ON d.id_pedido = p.id_pedido
              LEFT JOIN LATERAL (
                  SELECT MIN(h.cambiado_en) AS iniciado_en
                    FROM historial_estados_pedido h
                   WHERE h.id_pedido = p.id_pedido
                     AND h.estado_nuevo = 'en_preparacion'
              ) cocina ON TRUE
             WHERE p.estado = 'en_preparacion'
             ORDER BY iniciado_en, d.id_detalle;
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var orders = new Dictionary<long, KitchenBuilder>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var orderId = reader.GetInt64(0);
            if (!orders.TryGetValue(orderId, out var order))
            {
                order = new KitchenBuilder(orderId, reader.GetString(1), reader.GetString(2),
                    reader.GetFieldValue<DateTimeOffset>(3), reader.IsDBNull(7) ? null : reader.GetInt32(7));
                orders.Add(orderId, order);
            }

            var quantity = reader.GetInt32(4);
            var name = reader.GetString(5);
            var details = reader.IsDBNull(6) ? null : reader.GetString(6);
            var text = string.IsNullOrWhiteSpace(details) ? name : $"{name} — {details}";
            order.Products.Add(quantity == 1 ? text : $"{quantity} × {text}");
        }

        return orders.Values.Select(order => new KitchenOrderSummary(
            order.Id, order.Status, order.DeliveryType, order.CreatedAt, order.Products, order.OrderNumber)).ToList();
    }

    public async Task<IReadOnlyList<KitchenPerformanceSummary>> GetKitchenPerformanceAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT p.tipo_entrega,
                   COUNT(*)::int,
                   AVG(EXTRACT(EPOCH FROM (p.listo_en - COALESCE(cocina.iniciado_en, p.creado_en))) / 60.0)::double precision
              FROM pedidos p
              LEFT JOIN LATERAL (
                  SELECT MIN(h.cambiado_en) AS iniciado_en
                    FROM historial_estados_pedido h
                   WHERE h.id_pedido = p.id_pedido
                     AND h.estado_nuevo = 'en_preparacion'
              ) cocina ON TRUE
             WHERE p.listo_en IS NOT NULL
               AND p.id_turno = (SELECT id_turno FROM turnos WHERE estado = 'abierto' LIMIT 1)
               AND p.tipo_entrega IN ('delivery', 'retiro')
             GROUP BY p.tipo_entrega;
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var performance = new List<KitchenPerformanceSummary>();
        while (await reader.ReadAsync(cancellationToken))
        {
            performance.Add(new KitchenPerformanceSummary(
                reader.GetString(0), reader.GetInt32(1),
                reader.IsDBNull(2) ? null : reader.GetDouble(2)));
        }

        return performance;
    }

    public async Task<KitchenPrintJob?> ClaimKitchenPrintJobAsync(
        string workerId,
        CancellationToken cancellationToken, bool onlyDeferred = false)
    {
        var normalizedWorkerId = NormalizePrintWorkerId(workerId);
        var claimToken = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        PrintJobHeader? header = null;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT p.id_pedido, p.tipo_entrega, p.canal_origen,
                       COALESCE(cocina.iniciado_en, p.creado_en) AS iniciado_en,
                       COALESCE(e.nombre_receptor, p.nombre_contacto, c.nombre),
                       COALESCE(e.telefono_receptor, p.telefono_contacto, c.telefono),
                       CASE WHEN e.id_entrega IS NULL THEN NULL ELSE
                           CONCAT_WS(', ', CONCAT_WS(' ', e.calle, e.numero),
                               NULLIF(e.departamento, ''), e.comuna, NULLIF(e.referencia, ''))
                       END,
                       p.numero_turno, p.pago_pendiente
                  FROM pedidos p
                  LEFT JOIN clientes c ON c.id_cliente = p.id_cliente
                  LEFT JOIN entregas_pedido e ON e.id_pedido = p.id_pedido
                  LEFT JOIN LATERAL (
                      SELECT MIN(h.cambiado_en) AS iniciado_en
                        FROM historial_estados_pedido h
                       WHERE h.id_pedido = p.id_pedido
                         AND h.estado_nuevo = 'en_preparacion'
                  ) cocina ON TRUE
                 WHERE p.pendiente_impresion = TRUE
                   AND (NOT @only_deferred OR p.pago_pendiente OR p.id_operacion_cobro IS NOT NULL)
                   AND p.impreso_en IS NULL
                   AND (p.estado = 'en_preparacion' OR ((p.pago_pendiente OR p.id_operacion_cobro IS NOT NULL) AND p.estado IN ('listo','en_reparto','entregado')))
                   AND p.impresion_reintentar_en <= NOW()
                   AND (p.impresion_tomada_en IS NULL OR p.impresion_tomada_en < NOW() - INTERVAL '2 minutes')
                 ORDER BY iniciado_en, p.id_pedido
                 LIMIT 1
                 FOR UPDATE OF p SKIP LOCKED;
                """;
            command.Parameters.AddWithValue("only_deferred", onlyDeferred);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                header = new PrintJobHeader(
                    reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                    reader.GetFieldValue<DateTimeOffset>(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetInt32(7), reader.GetBoolean(8));
            }
        }

        if (header is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE pedidos
                   SET impresion_token = @claim_token,
                       impresion_tomada_en = NOW(),
                       impresion_tomada_por = @worker_id,
                       intentos_impresion = intentos_impresion + 1,
                       ultimo_error_impresion = NULL
                 WHERE id_pedido = @order_id;
                """;
            command.Parameters.AddWithValue("claim_token", claimToken);
            command.Parameters.AddWithValue("worker_id", normalizedWorkerId);
            command.Parameters.AddWithValue("order_id", header.OrderId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var items = new List<KitchenPrintItem>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT cantidad, nombre_producto, observaciones
                  FROM detalle_pedidos
                 WHERE id_pedido = @order_id
                 ORDER BY id_detalle;
                """;
            command.Parameters.AddWithValue("order_id", header.OrderId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(new KitchenPrintItem(
                    reader.GetInt32(0), reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return new KitchenPrintJob(
            claimToken, header.OrderId, header.DeliveryType, header.Channel, header.CreatedAt,
            header.CustomerName, header.CustomerPhone, header.DeliveryAddress, items, header.OrderNumber, header.PaymentPending);
    }

    public async Task<bool> CompleteKitchenPrintJobAsync(
        Guid claimToken,
        string workerId,
        CancellationToken cancellationToken)
    {
        var normalizedWorkerId = NormalizePrintWorkerId(workerId);
        await using var command = dataSource.CreateCommand("""
            UPDATE pedidos
               SET pendiente_impresion = FALSE,
                   impreso_en = NOW(),
                   impreso_por = @worker_id,
                   impresion_token = NULL,
                   impresion_tomada_en = NULL,
                   impresion_tomada_por = NULL,
                   ultimo_error_impresion = NULL
             WHERE impresion_token = @claim_token
               AND impresion_tomada_por = @worker_id
               AND pendiente_impresion = TRUE
               AND impreso_en IS NULL;
            """);
        command.Parameters.AddWithValue("claim_token", claimToken);
        command.Parameters.AddWithValue("worker_id", normalizedWorkerId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> FailKitchenPrintJobAsync(
        Guid claimToken,
        string workerId,
        string error,
        CancellationToken cancellationToken)
    {
        var normalizedWorkerId = NormalizePrintWorkerId(workerId);
        if (string.IsNullOrWhiteSpace(error)) throw new ArgumentException("Indica el motivo del fallo de impresión.");
        var normalizedError = error.Trim();
        if (normalizedError.Length > 500) normalizedError = normalizedError[..500];

        await using var command = dataSource.CreateCommand("""
            UPDATE pedidos
               SET impresion_token = NULL,
                   impresion_tomada_en = NULL,
                   impresion_tomada_por = NULL,
                   impresion_reintentar_en = NOW() + INTERVAL '1 minute',
                   ultimo_error_impresion = @error
             WHERE impresion_token = @claim_token
               AND impresion_tomada_por = @worker_id
               AND pendiente_impresion = TRUE
               AND impreso_en IS NULL;
            """);
        command.Parameters.AddWithValue("claim_token", claimToken);
        command.Parameters.AddWithValue("worker_id", normalizedWorkerId);
        command.Parameters.AddWithValue("error", normalizedError);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<CashShift?> GetCurrentShiftAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT t.id_turno, t.estado, t.abierto_en, t.cerrado_en,
                   t.id_usuario_apertura, u.nombre, t.monto_inicial, t.es_prueba,
                   t.espera_minima_minutos, t.espera_maxima_minutos
              FROM turnos t
              JOIN usuarios u ON u.id_usuario = t.id_usuario_apertura
             WHERE t.estado = 'abierto'
             LIMIT 1;
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadShift(reader) : null;
    }

    public async Task<CashShift?> UpdateEstimatedWaitAsync(
        long shiftId, UpdateEstimatedWait request, CancellationToken cancellationToken)
    {
        if ((request.MinMinutes is null) != (request.MaxMinutes is null))
            throw new ArgumentException("Indica ambos límites del tiempo de espera o deja ambos vacíos.");
        if (request.MinMinutes is int min && (min < 5 || min > 240))
            throw new ArgumentException("El tiempo mínimo debe estar entre 5 y 240 minutos.");
        if (request.MaxMinutes is int max && (max < 5 || max > 240))
            throw new ArgumentException("El tiempo máximo debe estar entre 5 y 240 minutos.");
        if (request.MinMinutes > request.MaxMinutes)
            throw new ArgumentException("El tiempo mínimo no puede ser mayor que el máximo.");

        await using var command = dataSource.CreateCommand("""
            UPDATE turnos
               SET espera_minima_minutos = @min_minutes,
                   espera_maxima_minutos = @max_minutes,
                   actualizado_en = NOW()
             WHERE id_turno = @shift_id AND estado = 'abierto'
            RETURNING id_turno, estado, abierto_en, cerrado_en, id_usuario_apertura,
                      (SELECT nombre FROM usuarios WHERE id_usuario=id_usuario_apertura),
                      monto_inicial, es_prueba, espera_minima_minutos, espera_maxima_minutos;
            """);
        command.Parameters.AddWithValue("shift_id", shiftId);
        command.Parameters.Add("min_minutes", NpgsqlDbType.Integer).Value =
            (object?)request.MinMinutes ?? DBNull.Value;
        command.Parameters.Add("max_minutes", NpgsqlDbType.Integer).Value =
            (object?)request.MaxMinutes ?? DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadShift(reader) : null;
    }

    public async Task<CashShift> OpenShiftAsync(decimal openingAmount, bool isTest, long userId, CancellationToken cancellationToken)
    {
        if (openingAmount < 0) throw new ArgumentException("El monto inicial no puede ser negativo.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        var existing = await GetOpenShiftAsync(connection, transaction, false, cancellationToken);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return existing;
        }

        CashShift shift;
        await using (var shiftCommand = connection.CreateCommand())
        {
            shiftCommand.Transaction = transaction;
            shiftCommand.CommandText = """
                INSERT INTO turnos (id_usuario_apertura, estado, monto_inicial, es_prueba)
                SELECT @user_id, 'abierto', @opening_amount, @is_test
                 WHERE EXISTS(SELECT 1 FROM usuarios WHERE id_usuario=@user_id AND estado='activo')
                RETURNING id_turno, estado, abierto_en, cerrado_en, id_usuario_apertura, monto_inicial,
                          (SELECT nombre FROM usuarios WHERE id_usuario=@user_id), es_prueba;
                """;
            shiftCommand.Parameters.AddWithValue("user_id", userId);
            shiftCommand.Parameters.AddWithValue("opening_amount", openingAmount);
            shiftCommand.Parameters.AddWithValue("is_test", isTest);
            await using var reader = await shiftCommand.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) throw new ArgumentException("El usuario de caja no está activo.");
            shift = new CashShift(reader.GetInt64(0), reader.GetString(1),
                reader.GetFieldValue<DateTimeOffset>(2), null, reader.GetInt64(4), reader.GetString(6), reader.GetDecimal(5), reader.GetBoolean(7), null, null);
        }

        await transaction.CommitAsync(cancellationToken);
        return shift;
    }

    public async Task<CashMovement?> AddCashMovementAsync(
        long shiftId, CreateCashMovement movement, CancellationToken cancellationToken)
    {
        var type = movement.Type.Trim().ToLowerInvariant();
        if (type is not ("ingreso" or "retiro" or "gasto"))
            throw new ArgumentException("El tipo de movimiento debe ser ingreso, retiro o gasto.");
        if (movement.Amount <= 0) throw new ArgumentException("El monto del movimiento debe ser mayor que cero.");
        if (string.IsNullOrWhiteSpace(movement.Reason)) throw new ArgumentException("Ingresa el motivo del movimiento.");
        if (movement.Reason.Trim().Length > 250) throw new ArgumentException("El motivo no puede superar 250 caracteres.");

        await using var command = dataSource.CreateCommand("""
            INSERT INTO movimientos_caja (id_turno, tipo, monto, motivo)
            SELECT @shift_id, @type, @amount, @reason
             WHERE EXISTS (SELECT 1 FROM turnos WHERE id_turno = @shift_id AND estado = 'abierto')
            RETURNING id_movimiento, tipo, monto, motivo, creado_en;
            """);
        command.Parameters.AddWithValue("shift_id", shiftId);
        command.Parameters.AddWithValue("type", type);
        command.Parameters.AddWithValue("amount", movement.Amount);
        command.Parameters.AddWithValue("reason", movement.Reason.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new CashMovement(reader.GetInt64(0), reader.GetString(1), reader.GetDecimal(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4))
            : null;
    }

    public async Task<CashShiftReport?> GetShiftReportAsync(long shiftId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await BuildShiftReportAsync(connection, null, shiftId, cancellationToken);
    }

    public async Task<CashShiftReport?> CloseShiftAsync(
        long shiftId, CloseCashShift request, long userId, CancellationToken cancellationToken)
    {
        if (request.CountedCash < 0) throw new ArgumentException("El efectivo contado no puede ser negativo.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var current = await GetOpenShiftAsync(connection, transaction, true, cancellationToken);
        if (current is null || current.ShiftId != shiftId)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }

        await using (var unpaid = new NpgsqlCommand("SELECT COUNT(*) FROM pedidos WHERE id_turno=@shift AND pago_pendiente AND estado<>'cancelado'", connection, transaction))
        {
            unpaid.Parameters.AddWithValue("shift", shiftId);
            if (Convert.ToInt64(await unpaid.ExecuteScalarAsync(cancellationToken)) > 0)
                throw new ArgumentException("Hay pedidos por pagar. Cóbralos o cancélalos antes de cerrar el turno.");
        }

        var report = await BuildShiftReportAsync(connection, transaction, shiftId, cancellationToken)
            ?? throw new InvalidOperationException("No se pudo calcular el arqueo del turno.");
        var difference = request.CountedCash - report.ExpectedCash;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE turnos
                   SET estado = 'cerrado', cerrado_en = NOW(),
                       id_usuario_cierre = @user_id,
                       efectivo_contado = @counted_cash,
                       efectivo_esperado = @expected_cash,
                       diferencia_efectivo = @difference,
                       observaciones = @notes,
                       actualizado_en = NOW()
                 WHERE id_turno = @shift_id AND estado = 'abierto'
                RETURNING id_turno;
                """;
            command.Parameters.AddWithValue("shift_id", shiftId);
            command.Parameters.AddWithValue("user_id", userId);
            command.Parameters.AddWithValue("counted_cash", request.CountedCash);
            command.Parameters.AddWithValue("expected_cash", report.ExpectedCash);
            command.Parameters.AddWithValue("difference", difference);
            command.Parameters.Add("notes", NpgsqlDbType.Text).Value = (object?)request.Notes?.Trim() ?? DBNull.Value;
            if (await command.ExecuteScalarAsync(cancellationToken) is null) return null;
        }

        await transaction.CommitAsync(cancellationToken);
        return await GetShiftReportAsync(shiftId, cancellationToken);
    }

    public Task<bool> MarkOrderReadyAsync(long orderId, long userId, CancellationToken cancellationToken, string source = "cocina") =>
        ChangeOrderStateAsync(orderId, "en_preparacion", "listo", userId, source, cancellationToken);

    public async Task<bool> MarkOrderOutForDeliveryAsync(long orderId, long userId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("SELECT tipo_entrega FROM pedidos WHERE id_pedido=@id;");
        command.Parameters.AddWithValue("id", orderId);
        var deliveryType = await command.ExecuteScalarAsync(cancellationToken) as string;
        if (deliveryType is null) return false;
        if (!deliveryType.Equals("delivery", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Solo los pedidos delivery pueden marcarse en reparto.");
        return await ChangeOrderStateAsync(orderId, "listo", "entregado", userId, "caja", cancellationToken);
    }

    private async Task<bool> ChangeOrderStateAsync(
        long orderId, string expectedStatus, string newStatus, long userId, string source, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        string? currentStatus;
        await using (var current = connection.CreateCommand())
        {
            current.Transaction = transaction;
            current.CommandText = "SELECT estado FROM pedidos WHERE id_pedido=@id FOR UPDATE;";
            current.Parameters.AddWithValue("id", orderId);
            currentStatus = await current.ExecuteScalarAsync(cancellationToken) as string;
        }
        if (currentStatus is null) return false;
        if (currentStatus != expectedStatus)
            throw new InvalidOperationException($"El pedido está en estado '{currentStatus}' y no puede pasar a '{newStatus}'.");
        await SetAuditContextAsync(connection, transaction, userId, source, null, cancellationToken);
        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = "UPDATE pedidos SET estado=@status WHERE id_pedido=@id;";
            update.Parameters.AddWithValue("status", newStatus);
            update.Parameters.AddWithValue("id", orderId);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        if (newStatus == "listo") await AwardPaidReadyOrderPointsAsync(connection, transaction, orderId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static async Task AwardPaidReadyOrderPointsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        long orderId, CancellationToken cancellationToken)
    {
            await using var points = connection.CreateCommand();
            points.Transaction = transaction;
            points.CommandText = """
                WITH pedido AS (
                    SELECT p.id_pedido,p.id_cliente,p.total,r.id_regla,r.monto_por_punto,r.dias_vigencia
                      FROM pedidos p
                      JOIN LATERAL (
                          SELECT id_regla,monto_por_punto,compra_minima,dias_vigencia FROM reglas_fidelizacion
                           WHERE activa AND vigente_desde<=NOW() AND (vigente_hasta IS NULL OR vigente_hasta>NOW())
                           ORDER BY vigente_desde DESC,id_regla DESC LIMIT 1
                      ) r ON TRUE
                     WHERE p.id_pedido=@id AND p.id_cliente IS NOT NULL AND NOT p.pago_pendiente AND p.estado IN ('listo','entregado','en_reparto')
                       AND p.total>=GREATEST(r.monto_por_punto,r.compra_minima)
                       AND NOT EXISTS(SELECT 1 FROM movimiento_puntos m WHERE m.id_pedido=p.id_pedido AND m.tipo='acumulacion')
                ), cuenta AS (
                    INSERT INTO cuentas_fidelizacion(id_cliente)
                    SELECT id_cliente FROM pedido ON CONFLICT(id_cliente) DO NOTHING
                ), bloqueada AS (
                    SELECT cf.id_cuenta,cf.saldo_puntos,p.id_pedido,p.id_regla,p.dias_vigencia,
                           FLOOR(p.total/p.monto_por_punto)::int AS ganados
                      FROM pedido p JOIN cuentas_fidelizacion cf ON cf.id_cliente=p.id_cliente
                     WHERE cf.estado='activa' FOR UPDATE OF cf
                ), actualizada AS (
                    UPDATE cuentas_fidelizacion cf
                       SET saldo_puntos=cf.saldo_puntos+b.ganados,
                           puntos_acumulados=cf.puntos_acumulados+b.ganados,actualizado_en=NOW()
                      FROM bloqueada b WHERE cf.id_cuenta=b.id_cuenta
                    RETURNING cf.id_cuenta,b.id_pedido,b.id_regla,b.dias_vigencia,b.ganados,
                              b.saldo_puntos AS anterior,cf.saldo_puntos AS resultante
                )
                INSERT INTO movimiento_puntos(id_cuenta,id_pedido,id_regla,tipo,puntos,saldo_anterior,saldo_resultante,descripcion,vence_en)
                SELECT id_cuenta,id_pedido,id_regla,'acumulacion',ganados,anterior,resultante,
                       'Puntos por pedido completado',CASE WHEN dias_vigencia IS NULL THEN NULL ELSE NOW()+make_interval(days=>dias_vigencia) END
                  FROM actualizada;
                """;
            points.Parameters.AddWithValue("id", orderId);
            await points.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task SetAuditContextAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, long? userId,
        string source, string? reason, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT set_config('kameron.usuario_id',@user_id,true),
                   set_config('kameron.origen',@source,true),
                   set_config('kameron.motivo',@reason,true);
            """;
        command.Parameters.AddWithValue("user_id", userId?.ToString() ?? string.Empty);
        command.Parameters.AddWithValue("source", source);
        command.Parameters.AddWithValue("reason", reason ?? string.Empty);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<long?> GetOpenShiftIdAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id_turno FROM turnos WHERE estado = 'abierto' LIMIT 1 FOR SHARE;";
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }

    private static async Task<CashShift?> GetOpenShiftAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, bool lockRow,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT t.id_turno, t.estado, t.abierto_en, t.cerrado_en,
                   t.id_usuario_apertura, u.nombre, t.monto_inicial, t.es_prueba,
                   t.espera_minima_minutos, t.espera_maxima_minutos
              FROM turnos t
              JOIN usuarios u ON u.id_usuario = t.id_usuario_apertura
             WHERE t.estado = 'abierto'
             LIMIT 1{(lockRow ? " FOR UPDATE OF t" : string.Empty)};
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadShift(reader) : null;
    }

    private static CashShift ReadShift(NpgsqlDataReader reader) => new(
        reader.GetInt64(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2),
        reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
        reader.GetInt64(4), reader.GetString(5), reader.GetDecimal(6), reader.GetBoolean(7),
        reader.IsDBNull(8) ? null : reader.GetInt32(8),
        reader.IsDBNull(9) ? null : reader.GetInt32(9));

    private static async Task<CashShiftReport?> BuildShiftReportAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, long shiftId,
        CancellationToken cancellationToken)
    {
        CashShift shift;
        decimal? countedCash;
        decimal? cashDifference;
        await using (var shiftCommand = connection.CreateCommand())
        {
            shiftCommand.Transaction = transaction;
            shiftCommand.CommandText = """
                SELECT t.id_turno, t.estado, t.abierto_en, t.cerrado_en,
                       t.id_usuario_apertura, u.nombre, t.monto_inicial, t.es_prueba,
                       t.espera_minima_minutos, t.espera_maxima_minutos,
                       t.efectivo_contado, t.diferencia_efectivo
                  FROM turnos t
                  JOIN usuarios u ON u.id_usuario = t.id_usuario_apertura
                 WHERE t.id_turno = @shift_id;
                """;
            shiftCommand.Parameters.AddWithValue("shift_id", shiftId);
            await using var reader = await shiftCommand.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            shift = ReadShift(reader);
            countedCash = reader.IsDBNull(10) ? null : reader.GetDecimal(10);
            cashDifference = reader.IsDBNull(11) ? null : reader.GetDecimal(11);
        }

        int orderCount;
        decimal totalSales;
        decimal cashSales;
        decimal cardSales;
        decimal edenredSales;
        decimal otherSales;
        await using (var totalsCommand = connection.CreateCommand())
        {
            totalsCommand.Transaction = transaction;
            totalsCommand.CommandText = """
                WITH reembolsado AS (
                    SELECT id_pago,COALESCE(SUM(monto),0) AS monto
                      FROM reembolsos_pago WHERE estado='procesado' GROUP BY id_pago
                ), por_pedido AS (
                    SELECT o.id_pedido, GREATEST(COALESCE(o.total, 0)-COALESCE(SUM(r.monto),0),0) AS total,
                           COALESCE(SUM(GREATEST(p.monto-COALESCE(r.monto,0),0)) FILTER (WHERE p.estado IN ('aprobado','reembolsado')), 0) AS pagado,
                           COALESCE(SUM(GREATEST(p.monto-COALESCE(r.monto,0),0)) FILTER (WHERE p.estado IN ('aprobado','reembolsado') AND p.metodo = 'efectivo'), 0) AS efectivo,
                           COALESCE(SUM(GREATEST(p.monto-COALESCE(r.monto,0),0)) FILTER (WHERE p.estado IN ('aprobado','reembolsado') AND p.metodo = 'tarjeta'), 0) AS tarjeta,
                           COALESCE(SUM(GREATEST(p.monto-COALESCE(r.monto,0),0)) FILTER (WHERE p.estado IN ('aprobado','reembolsado') AND p.metodo = 'edenred'), 0) AS edenred,
                           COALESCE(SUM(GREATEST(p.monto-COALESCE(r.monto,0),0)) FILTER (WHERE p.estado IN ('aprobado','reembolsado') AND p.metodo NOT IN ('efectivo','tarjeta','edenred')), 0) AS otros
                      FROM pedidos o
                      LEFT JOIN pagos p ON p.id_pedido = o.id_pedido
                      LEFT JOIN reembolsado r ON r.id_pago=p.id_pago
                     WHERE o.id_turno = @shift_id AND o.estado <> 'cancelado' AND NOT o.pago_pendiente
                     GROUP BY o.id_pedido, o.total
                )
                SELECT COUNT(*)::int,
                       COALESCE(SUM(total), 0),
                       COALESCE(SUM(efectivo - GREATEST(pagado - total, 0)), 0),
                       COALESCE(SUM(tarjeta), 0), COALESCE(SUM(edenred), 0), COALESCE(SUM(otros), 0)
                  FROM por_pedido;
                """;
            totalsCommand.Parameters.AddWithValue("shift_id", shiftId);
            await using var reader = await totalsCommand.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            orderCount = reader.GetInt32(0);
            totalSales = reader.GetDecimal(1);
            cashSales = reader.GetDecimal(2);
            cardSales = reader.GetDecimal(3);
            edenredSales = reader.GetDecimal(4);
            otherSales = reader.GetDecimal(5);
        }

        var movements = new List<CashMovement>();
        await using (var movementsCommand = connection.CreateCommand())
        {
            movementsCommand.Transaction = transaction;
            movementsCommand.CommandText = """
                SELECT id_movimiento, tipo, monto, motivo, creado_en
                  FROM movimientos_caja WHERE id_turno = @shift_id ORDER BY creado_en;
                """;
            movementsCommand.Parameters.AddWithValue("shift_id", shiftId);
            await using var reader = await movementsCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                movements.Add(new CashMovement(reader.GetInt64(0), reader.GetString(1), reader.GetDecimal(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4)));
        }

        var orders = new List<ShiftOrderReport>();
        await using (var ordersCommand = connection.CreateCommand())
        {
            ordersCommand.Transaction = transaction;
            ordersCommand.CommandText = """
                SELECT id_pedido, tipo_entrega, COALESCE(total, 0), creado_en, numero_turno
                  FROM pedidos WHERE id_turno = @shift_id AND estado <> 'cancelado' AND NOT pago_pendiente ORDER BY creado_en;
                """;
            ordersCommand.Parameters.AddWithValue("shift_id", shiftId);
            await using var reader = await ordersCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                orders.Add(new ShiftOrderReport(
                    reader.GetInt64(0), reader.GetString(1), reader.GetDecimal(2),
                    reader.GetFieldValue<DateTimeOffset>(3), reader.IsDBNull(4) ? null : reader.GetInt32(4)));
        }

        var income = movements.Where(item => item.Type == "ingreso").Sum(item => item.Amount);
        var withdrawals = movements.Where(item => item.Type == "retiro").Sum(item => item.Amount);
        var expenses = movements.Where(item => item.Type == "gasto").Sum(item => item.Amount);
        var expectedCash = shift.OpeningAmount + cashSales + income - withdrawals - expenses;
        return new CashShiftReport(shift, orderCount, totalSales, cashSales, cardSales, edenredSales, otherSales,
            income, withdrawals, expenses, expectedCash, countedCash, cashDifference, orders, movements);
    }

    private static async Task<ValidatedItem> ValidateItemAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CreateLocalOrderItem item,
        bool useOfflineSnapshot,
        CancellationToken cancellationToken)
    {
        var note = ItemNoteRules.Normalize(item.Note);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT p.nombre_producto,
                   COALESCE(CASE WHEN pa.activa = TRUE
                                      AND pa.precio_oferta IS NOT NULL
                                      AND pa.precio_oferta < p.precio
                                      AND (pa.vigente_desde IS NULL OR pa.vigente_desde <= NOW())
                                      AND (pa.vigente_hasta IS NULL OR pa.vigente_hasta > NOW())
                                 THEN pa.precio_oferta END, p.precio),
                   p.requiere_configuracion,
                   o.numero_opcion, o.ingredientes, o.id_producto_envoltura_fija,
                   pe.precio_adicional, e.nombre, s.nombre, p.descripcion,
                   p.cantidad_rolls_promocion,p.cantidad_salsas_promocion,
                   (SELECT c.nombre_categoria FROM categorias c WHERE c.id_categoria=p.id_categoria),
                   EXISTS(SELECT 1 FROM bebida_opciones b WHERE b.id_producto=p.id_producto),
                   bo.nombre, ac.habilitada, ac.opciones::text
              FROM productos p
              LEFT JOIN promociones_admin pa ON pa.id_producto = p.id_producto
              LEFT JOIN opciones_roll o
                ON o.id_opcion_roll = @option_id AND o.id_producto = p.id_producto
               AND (@historical = TRUE OR o.activa = TRUE)
              LEFT JOIN producto_envolturas pe
                ON pe.id_producto_envoltura = @wrapper_id AND pe.id_producto = p.id_producto
               AND (@historical = TRUE OR pe.activa = TRUE)
              LEFT JOIN envolturas e
                ON e.id_envoltura = pe.id_envoltura AND (@historical = TRUE OR e.activa = TRUE)
              LEFT JOIN salsas s
                ON s.id_salsa = @sauce_id AND (@historical = TRUE OR (s.activa = TRUE AND s.incluida = TRUE))
              LEFT JOIN bebida_opciones bo ON bo.id_opcion_bebida=@beverage_id AND bo.id_producto=p.id_producto AND (@historical OR bo.disponible)
              LEFT JOIN configuracion_aderezos_producto ac ON ac.id_producto=p.id_producto
             WHERE p.id_producto = @product_id
               AND (@historical = TRUE OR (p.activo = TRUE AND p.disponible = TRUE))
               AND (@historical OR NOT EXISTS(SELECT 1 FROM salsas sx WHERE sx.id_producto_extra=p.id_producto AND NOT sx.activa));
            """;
        command.Parameters.AddWithValue("product_id", item.ProductId);
        command.Parameters.Add("option_id", NpgsqlDbType.Bigint).Value = (object?)item.OptionId ?? DBNull.Value;
        command.Parameters.Add("wrapper_id", NpgsqlDbType.Bigint).Value = (object?)item.ProductWrapperId ?? DBNull.Value;
        command.Parameters.Add("sauce_id", NpgsqlDbType.Bigint).Value = (object?)item.SauceId ?? DBNull.Value;
        command.Parameters.Add("beverage_id", NpgsqlDbType.Bigint).Value = (object?)item.BeverageOptionId ?? DBNull.Value;
        command.Parameters.AddWithValue("historical", useOfflineSnapshot);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new ArgumentException($"El producto {item.ProductId} no existe o no está disponible.");
        }

        var name = reader.GetString(0);
        var basePrice = reader.GetDecimal(1);
        var requiresConfiguration = reader.GetBoolean(2);
        var configuredCondiments = reader.IsDBNull(15) ? null
            : KameronSushi.Application.Admin.ProductCondimentRules.Available(reader.GetBoolean(15), reader.GetString(16));
        if (reader.GetString(12).Equals("Bebidas", StringComparison.OrdinalIgnoreCase)) configuredCondiments = [];
        // Offline sales retain the choices recorded when sold, even if availability changed afterwards.
        if (useOfflineSnapshot && item.Condiments is not null)
            configuredCondiments = item.Condiments.Select(KameronSushi.Shared.CondimentRules.ValidateName).ToArray();
        var condimentDetails = KameronSushi.Shared.CondimentRules.Describe(
            name, reader.IsDBNull(12) ? "" : reader.GetString(12), item.Condiments, configuredCondiments);
        var promotionRollCount = reader.GetInt32(10);
        var promotionSauceCount = reader.GetInt32(11);
        var beverageDetails = KameronSushi.Shared.BeverageRules.Describe(reader.GetBoolean(13),item.BeverageOptionId,reader.IsDBNull(14)?null:reader.GetString(14));
        if(beverageDetails is not null && (requiresConfiguration || promotionRollCount>0))
            throw new ArgumentException("La selección de bebida no se combina con la configuración de rolls.");
        if (condimentDetails is not null && (requiresConfiguration || promotionRollCount > 0))
            throw new ArgumentException("Los aderezos no se combinan con la configuración de roll.");
        if (promotionRollCount > 0)
        {
            if (item.OptionId is not null || item.ProductWrapperId is not null || item.SauceId is not null)
                throw new ArgumentException($"La promoción {name} debe usar su selección múltiple de cortes.");

            // Npgsql no permite ejecutar las consultas de cada roll mientras el lector
            // de la consulta principal continúa abierto sobre la misma conexión.
            await reader.DisposeAsync();
            var promotionValidation = await ValidatePromotionSelectionsAsync(
                connection, transaction, item, name, promotionRollCount, promotionSauceCount,
                useOfflineSnapshot, cancellationToken);
            var unitPrice = useOfflineSnapshot
                ? item.UnitPrice!.Value
                : basePrice + promotionValidation.WrapperSurcharge;
            return new ValidatedItem(item.ProductId,name,item.Quantity,unitPrice,false,
                null,null,null,null,null,null,null,ItemNoteRules.Append(promotionValidation.Details, note));
        }
        if (!requiresConfiguration)
        {
            if (item.OptionId is not null || item.ProductWrapperId is not null || item.SauceId is not null)
            {
                throw new ArgumentException($"El producto {name} no admite configuración de roll.");
            }
            var description = reader.IsDBNull(9) ? null : reader.GetString(9);
            if(beverageDetails is not null)description=KameronSushi.Shared.CondimentRules.Append(description,beverageDetails);
            if (condimentDetails is not null)
                description = KameronSushi.Shared.CondimentRules.Append(description, condimentDetails);
            var unitPrice = useOfflineSnapshot ? item.UnitPrice!.Value : basePrice;
            return new ValidatedItem(item.ProductId, name, item.Quantity, unitPrice, false,
                null, null, null, null, null, null, null, ItemNoteRules.Append(description, note));
        }

        if (reader.IsDBNull(3) || reader.IsDBNull(6) || reader.IsDBNull(7) || reader.IsDBNull(8))
        {
            throw new ArgumentException($"La configuración elegida para {name} no es válida.");
        }

        long? fixedWrapperId = reader.IsDBNull(5) ? null : reader.GetInt64(5);
        if (fixedWrapperId is not null && fixedWrapperId != item.ProductWrapperId)
        {
            throw new ArgumentException($"La opción elegida para {name} requiere su envoltura fija.");
        }

        var optionNumber = reader.GetInt16(3);
        var ingredients = reader.GetString(4);
        var wrapperPrice = reader.GetDecimal(6);
        var wrapperName = reader.GetString(7);
        if (reader.GetString(12).Equals("Hand rolls", StringComparison.OrdinalIgnoreCase) &&
            !wrapperName.Equals("Panko", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Los handrolls requieren envoltura de panko.");
        var sauceName = reader.GetString(8);
        var details = $"N.º {optionNumber} · {ingredients} · Envoltura: {wrapperName} · Salsa: {sauceName}";
        var configuredPrice = useOfflineSnapshot ? item.UnitPrice!.Value : basePrice + wrapperPrice;
        return new ValidatedItem(item.ProductId, name, item.Quantity, configuredPrice, true,
            item.OptionId, item.ProductWrapperId, item.SauceId, optionNumber, ingredients, wrapperName, sauceName, ItemNoteRules.Append(details, note));
    }

    private static async Task<PromotionSelectionValidation> ValidatePromotionSelectionsAsync(
        NpgsqlConnection connection,NpgsqlTransaction transaction,CreateLocalOrderItem item,string productName,
        int requiredRolls,int requiredSauces,bool historical,CancellationToken cancellationToken)
    {
        var rolls=item.PromotionRolls??[];
        var sauces=item.PromotionSauces??[];
        if(rolls.Count!=requiredRolls)
            throw new ArgumentException($"{productName} requiere exactamente {requiredRolls} rolls de 10 cortes.");
        if(sauces.Any(value=>value.Quantity<=0)||sauces.Sum(value=>value.Quantity)!=requiredSauces)
            throw new ArgumentException($"{productName} requiere exactamente {requiredSauces} salsas.");

        var maximumSameOption = PromotionRules.GetMaximumSelectionsPerOption(requiredRolls);
        var repeatedOption = rolls.GroupBy(value => value.OptionId)
            .FirstOrDefault(group => group.Count() > maximumSameOption);
        if (repeatedOption is not null)
            throw new ArgumentException(
                $"{productName} permite elegir el mismo número como máximo {maximumSameOption} veces, independiente de la envoltura.");

        var lines=new List<string>(requiredRolls+requiredSauces+2){$"Selección de {requiredRolls*10} cortes:"};
        decimal wrapperSurcharge = 0;
        for(var index=0;index<rolls.Count;index++)
        {
            var selection=rolls[index];
            await using var command=connection.CreateCommand();command.Transaction=transaction;
            command.CommandText="""
                SELECT o.numero_opcion,o.ingredientes,e.nombre,pe.precio_adicional
                  FROM opciones_roll o
                  JOIN productos p ON p.id_producto=o.id_producto
                  JOIN categorias c ON c.id_categoria=p.id_categoria
                  JOIN producto_envolturas pe ON pe.id_producto_envoltura=@wrapper AND pe.id_producto=p.id_producto
                  JOIN envolturas e ON e.id_envoltura=pe.id_envoltura
                 WHERE o.id_opcion_roll=@option AND c.nombre_categoria='Rolls'
                   AND p.nombre_producto NOT ILIKE 'Premium %'
                   AND o.numero_opcion BETWEEN 1 AND 44
                   AND (o.id_producto_envoltura_fija IS NULL OR o.id_producto_envoltura_fija=pe.id_producto_envoltura)
                   AND (@historical=TRUE OR (o.activa=TRUE AND p.activo=TRUE AND p.disponible=TRUE AND pe.activa=TRUE AND e.activa=TRUE));
                """;
            command.Parameters.AddWithValue("option",selection.OptionId);command.Parameters.AddWithValue("wrapper",selection.ProductWrapperId);
            command.Parameters.AddWithValue("historical",historical);
            await using var reader=await command.ExecuteReaderAsync(cancellationToken);
            if(!await reader.ReadAsync(cancellationToken))throw new ArgumentException($"El roll {index+1} de {productName} ya no está disponible o no coincide con su envoltura.");
            var surcharge = reader.GetDecimal(3);
            wrapperSurcharge += surcharge;
            var surchargeText = surcharge > 0
                ? $" (+${surcharge.ToString("N0", CultureInfo.GetCultureInfo("es-CL"))})"
                : string.Empty;
            lines.Add($"{index+1}. N.º {reader.GetInt16(0)} · {reader.GetString(1)} · Envoltura: {reader.GetString(2)}{surchargeText}");
        }
        lines.Add("Salsas:");
        foreach(var selection in sauces)
        {
            await using var command=connection.CreateCommand();command.Transaction=transaction;
            command.CommandText="SELECT nombre FROM salsas WHERE id_salsa=@id AND (@historical=TRUE OR (activa=TRUE AND incluida=TRUE));";
            command.Parameters.AddWithValue("id",selection.SauceId);command.Parameters.AddWithValue("historical",historical);
            var name=await command.ExecuteScalarAsync(cancellationToken) as string;
            if(name is null)throw new ArgumentException("Una de las salsas de la promoción ya no está disponible.");
            lines.Add($"- {selection.Quantity} × {name}");
        }
        return new PromotionSelectionValidation(string.Join("\n",lines), wrapperSurcharge);
    }

    private static string NormalizePaymentMethod(string method) => method.Trim().ToLowerInvariant() switch
    {
        "efectivo" => "efectivo",
        "tarjeta" => "tarjeta",
        "edenred" => "edenred",
        _ => throw new ArgumentException($"El método de pago '{method}' no es válido.")
    };

    private static string NormalizePrintWorkerId(string workerId)
    {
        if (string.IsNullOrWhiteSpace(workerId)) throw new ArgumentException("El equipo de impresión es obligatorio.");
        var normalized = workerId.Trim();
        if (normalized.Length > 150) throw new ArgumentException("El identificador del equipo no puede superar 150 caracteres.");
        return normalized;
    }

    private static async Task<bool> CustomerExistsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, long customerId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM clientes WHERE id_cliente = @id);";
        command.Parameters.AddWithValue("id", customerId);
        return Convert.ToBoolean(await command.ExecuteScalarAsync(cancellationToken));
    }

    private static string RequiredCustomerText(string? value, string field, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"El campo {field} es obligatorio.");
        var normalized = value.Trim();
        if (normalized.Length > maxLength)
            throw new ArgumentException($"El campo {field} no puede superar {maxLength} caracteres.");
        return normalized;
    }

    private static async Task<long> GetOrCreateCustomerAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string name,
        string phone,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            WITH existing AS (
                SELECT id_cliente
                  FROM clientes
                 WHERE telefono = @phone
                 ORDER BY creado_en
                 LIMIT 1
            ), inserted AS (
                INSERT INTO clientes (nombre, telefono)
                SELECT @name, @phone
                 WHERE NOT EXISTS (SELECT 1 FROM existing)
                RETURNING id_cliente
            )
            SELECT id_cliente FROM existing
            UNION ALL
            SELECT id_cliente FROM inserted
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("phone", phone);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("No se pudo registrar el cliente."));
    }

    private static async Task<LoyaltyAccount?> LockLoyaltyAccountAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, long customerId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT id_cuenta, saldo_puntos
              FROM cuentas_fidelizacion
             WHERE id_cliente = @customer_id AND estado = 'activa'
             FOR UPDATE;
            """;
        command.Parameters.AddWithValue("customer_id", customerId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new LoyaltyAccount(reader.GetInt64(0), reader.GetInt32(1))
            : null;
    }

    private static async Task<ValidatedReward> ValidateRewardAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CreateRewardItem item,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT pc.id_producto_canje, p.id_producto, p.nombre_producto, pc.coste_puntos,
                   pc.stock_disponible, pc.limite_por_pedido, p.requiere_configuracion
              FROM productos_canje pc
              JOIN productos p ON p.id_producto = pc.id_producto
             WHERE pc.id_producto_canje = @reward_id
               AND pc.activo = TRUE
               AND pc.vigente_desde <= NOW()
               AND (pc.vigente_hasta IS NULL OR pc.vigente_hasta > NOW())
               AND p.activo = TRUE AND p.disponible = TRUE
             FOR UPDATE OF pc;
            """;
        command.Parameters.AddWithValue("reward_id", item.RewardProductId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new ArgumentException("Uno de los productos canjeables ya no está disponible.");
        if (reader.GetBoolean(6)) throw new ArgumentException("Los productos configurables todavía no pueden canjearse por puntos.");
        int? stock = reader.IsDBNull(4) ? null : reader.GetInt32(4);
        int? limit = reader.IsDBNull(5) ? null : reader.GetInt32(5);
        if (stock is not null && item.Quantity > stock) throw new ArgumentException("No hay stock suficiente para uno de los canjes.");
        if (limit is not null && item.Quantity > limit) throw new ArgumentException("Se superó el límite por pedido de uno de los canjes.");
        return new ValidatedReward(
            reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
            reader.GetInt32(3), item.Quantity);
    }

    private static CatalogProduct ToCatalogProduct(ProductBuilder product) =>
        new(product.Id, product.Name, product.Category, product.Description, product.Price,
            product.OriginalPrice, product.ImageUrl, product.Available && (!product.RequiresBeverageOption || product.BeverageOptions.Count>0), product.PromotionRollCount, product.PromotionSauceCount,
            product.PromotionRollCount > 0 ? PromotionRules.GetMaximumSelectionsPerOption(product.PromotionRollCount) : 0,
            product.Options, product.Wrappers, product.Sauces, product.Selections,product.BeverageOptions,product.RequiresBeverageOption,
            product.CondimentOptions ?? KameronSushi.Shared.CondimentRules.EffectiveChoices(product.Name, product.Category));

    private static void Add<T>(Dictionary<long, List<T>> values, long key, T item)
    {
        if (!values.TryGetValue(key, out var list))
        {
            list = [];
            values.Add(key, list);
        }
        list.Add(item);
    }

    private static string? NormalizeOptionalContactPhone(string? phone)
        => OrderContactRules.NormalizePhone(phone);

    private static (string Street, string Number) SplitLocalDeliveryAddress(string address)
    {
        var normalized = string.Join(' ', address.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var lastSpace = normalized.LastIndexOf(' ');
        if (lastSpace > 0)
        {
            var possibleNumber = normalized[(lastSpace + 1)..].Trim().TrimEnd(',', '.');
            if (possibleNumber.Length <= 20 && possibleNumber.Any(char.IsDigit))
                return (normalized[..lastSpace].Trim(), possibleNumber);
        }
        return (normalized, "S/N");
    }

    private sealed class ProductBuilder(long id, string name, string category, string? description, decimal price, decimal? originalPrice, string? imageUrl, bool available, bool requiresConfiguration, int promotionRollCount, int promotionSauceCount)
    {
        public long Id { get; } = id;
        public string Name { get; } = name;
        public string Category { get; } = category;
        public string? Description { get; } = description;
        public decimal Price { get; } = price;
        public decimal? OriginalPrice { get; } = originalPrice;
        public string? ImageUrl { get; } = imageUrl;
        public bool Available { get; set; } = available;
        public bool RequiresConfiguration { get; } = requiresConfiguration;
        public int PromotionRollCount { get; } = promotionRollCount;
        public int PromotionSauceCount { get; } = promotionSauceCount;
        public List<CatalogRollOption> Options { get; } = [];
        public List<CatalogWrapper> Wrappers { get; } = [];
        public List<CatalogSauce> Sauces { get; } = [];
        public List<CatalogSelection> Selections { get; } = [];
        public bool RequiresBeverageOption { get; set; }
        public List<CatalogBeverageOption> BeverageOptions { get; } = [];
        public IReadOnlyList<string>? CondimentOptions { get; set; }
    }

    private sealed record OptionRow(long Id, long SourceProductId, short Number, string Name, string Ingredients, long? FixedWrapperId);
    private sealed record WrapperRow(long Id, long SourceProductId, string Name, decimal PriceAdjustment, bool IsDefault, bool Available);
    private sealed record PromotionSelectionValidation(string Details, decimal WrapperSurcharge);
    private sealed record ValidatedItem(
        long ProductId, string Name, int Quantity, decimal UnitPrice, bool RequiresConfiguration,
        long? OptionId, long? ProductWrapperId, long? SauceId, short? OptionNumber,
        string? Ingredients, string? WrapperName, string? SauceName, string? Details = null);
    private sealed record KitchenBuilder(
        long Id, string Status, string DeliveryType, DateTimeOffset CreatedAt, int? OrderNumber)
    {
        public List<string> Products { get; } = [];
    }
    private sealed record NormalizedPayment(string Method, decimal Amount);
    private sealed record LoyaltyAccount(long AccountId, int Points);
    private sealed record ValidatedReward(long RewardProductId, long ProductId, string Name, int PointsCost, int Quantity);
    private sealed record PrintJobHeader(
        long OrderId, string DeliveryType, string Channel, DateTimeOffset CreatedAt,
        string? CustomerName, string? CustomerPhone, string? DeliveryAddress, int? OrderNumber, bool PaymentPending);
    private sealed record PosOrderHeader(
        long Id, string Status, string DeliveryType, string Channel,
        decimal Subtotal, decimal Discount, decimal ShippingCost, decimal Total,
        string? Notes, string? CustomerName, string? CustomerPhone, string? ContactPhone,
        string? DeliveryAddress, DateTimeOffset CreatedAt, int? OrderNumber);
}
