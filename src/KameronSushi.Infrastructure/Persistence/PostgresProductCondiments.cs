using System.Text.Json;
using KameronSushi.Application.Admin;
using KameronSushi.Shared;
using Npgsql;
using NpgsqlTypes;

namespace KameronSushi.Infrastructure.Persistence;

public sealed partial class PostgresAdminStore
{
    private static async Task<(string Name, string Category)> EnsureCondimentProductAsync(NpgsqlConnection db, NpgsqlTransaction? tx, long id, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT p.nombre_producto,c.nombre_categoria,p.requiere_configuracion,p.cantidad_rolls_promocion,
                   EXISTS(SELECT 1 FROM bebida_opciones b WHERE b.id_producto=p.id_producto)
              FROM productos p JOIN categorias c ON c.id_categoria=p.id_categoria WHERE p.id_producto=@id
            """ + (tx is null ? "" : " FOR UPDATE OF p"), db, tx);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) throw new ArgumentException("El producto no existe.");
        if (reader.GetBoolean(2) || reader.GetInt32(3) > 0 || reader.GetBoolean(4) || reader.GetString(1).Equals("Bebidas", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Los aderezos se configuran en productos de comida sin selección de roll o bebida.");
        return (reader.GetString(0), reader.GetString(1));
    }

    public async Task<AdminProductCondiments> GetProductCondimentsAsync(long productId, CancellationToken ct)
    {
        await using var db = await dataSource.OpenConnectionAsync(ct);
        var product = await EnsureCondimentProductAsync(db, null, productId, ct);
        await using var command = new NpgsqlCommand("SELECT habilitada,opciones::text FROM configuracion_aderezos_producto WHERE id_producto=@id", db);
        command.Parameters.AddWithValue("id", productId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct)) return new(productId, reader.GetBoolean(0), ProductCondimentRules.Parse(reader.GetString(1)));
        var enabled = CondimentRules.AppliesTo(product.Name, product.Category);
        return new(productId, enabled, CondimentRules.Choices.Select(name => new AdminCondimentOption(name)).ToArray());
    }

    public async Task<AdminProductCondiments> SaveProductCondimentsAsync(long productId, SaveProductCondiments value, CancellationToken ct)
    {
        var normalized = ProductCondimentRules.Normalize(value);
        await using var db = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await EnsureCondimentProductAsync(db, tx, productId, ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO configuracion_aderezos_producto(id_producto,habilitada,opciones) VALUES(@id,@enabled,@options)
            ON CONFLICT(id_producto) DO UPDATE SET habilitada=EXCLUDED.habilitada,opciones=EXCLUDED.opciones,actualizado_en=NOW()
            """, db, tx);
        command.Parameters.AddWithValue("id", productId);
        command.Parameters.AddWithValue("enabled", normalized.Enabled);
        command.Parameters.AddWithValue("options", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(normalized.Options, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return new(productId, normalized.Enabled, normalized.Options);
    }
}

public sealed partial class PostgresPosStore
{
    private static async Task LoadProductCondimentsAsync(NpgsqlConnection db, List<ProductBuilder> products, CancellationToken ct)
    {
        if (products.Count == 0) return;
        var byId = products.ToDictionary(product => product.Id);
        await using var command = new NpgsqlCommand("SELECT id_producto,habilitada,opciones::text FROM configuracion_aderezos_producto WHERE id_producto=ANY(@ids)", db);
        command.Parameters.AddWithValue("ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint, byId.Keys.ToArray());
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) {
            var product = byId[reader.GetInt64(0)];
            product.CondimentOptions = product.RequiresConfiguration || product.PromotionRollCount > 0 || product.RequiresBeverageOption || product.Category.Equals("Bebidas", StringComparison.OrdinalIgnoreCase)
                ? [] : ProductCondimentRules.Available(reader.GetBoolean(1), reader.GetString(2));
        }
    }
}
