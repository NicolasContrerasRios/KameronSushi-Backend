using KameronSushi.Application.Pos;
using Npgsql;
using NpgsqlTypes;
namespace KameronSushi.Infrastructure.Persistence;
public sealed partial class PostgresPosStore
{
    private static async Task LoadBeverageOptionsAsync(NpgsqlConnection db,List<ProductBuilder> products,CancellationToken ct)
    {
        if(products.Count==0)return;
        var byId=products.ToDictionary(p=>p.Id);
        await using var command=new NpgsqlCommand("SELECT id_producto,id_opcion_bebida,nombre,disponible FROM bebida_opciones WHERE id_producto=ANY(@ids) ORDER BY nombre",db);
        command.Parameters.AddWithValue("ids",NpgsqlDbType.Array|NpgsqlDbType.Bigint,byId.Keys.ToArray());
        await using var reader=await command.ExecuteReaderAsync(ct);
        while(await reader.ReadAsync(ct)) {
            var product=byId[reader.GetInt64(0)];product.RequiresBeverageOption=true;
            if(reader.GetBoolean(3))product.BeverageOptions.Add(new(reader.GetInt64(1),reader.GetString(2)));
        }
    }
}
