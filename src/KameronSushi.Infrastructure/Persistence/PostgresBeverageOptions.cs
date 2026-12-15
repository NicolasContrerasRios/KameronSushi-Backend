using KameronSushi.Application.Admin;
using KameronSushi.Shared;
using Npgsql;

namespace KameronSushi.Infrastructure.Persistence;
public sealed partial class PostgresAdminStore
{
    private static async Task EnsureBeverageAsync(NpgsqlConnection db,NpgsqlTransaction? tx,long id,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("SELECT p.nombre_producto,c.nombre_categoria,p.requiere_configuracion,p.cantidad_rolls_promocion FROM productos p JOIN categorias c ON c.id_categoria=p.id_categoria WHERE p.id_producto=@id",db,tx);
        command.Parameters.AddWithValue("id",id);await using var reader=await command.ExecuteReaderAsync(ct);
        if(!await reader.ReadAsync(ct)||!BeverageRules.IsBeverage(reader.GetString(0),reader.GetString(1))||reader.GetBoolean(2)||reader.GetInt32(3)>0)
            throw new ArgumentException("Selecciona un producto de bebida. Los acompañamientos de sushi no admiten marcas de bebida.");
    }
    private static AdminBeverageOption ReadBeverage(NpgsqlDataReader r)=>new(r.GetInt64(0),r.GetInt64(1),r.GetString(2),r.GetBoolean(3));
    public async Task<IReadOnlyList<AdminBeverageOption>> GetBeverageOptionsAsync(long productId,CancellationToken ct)
    {
        await using var db=await dataSource.OpenConnectionAsync(ct);await EnsureBeverageAsync(db,null,productId,ct);
        await using var command=new NpgsqlCommand("SELECT id_opcion_bebida,id_producto,nombre,disponible FROM bebida_opciones WHERE id_producto=@product ORDER BY nombre",db);
        command.Parameters.AddWithValue("product",productId);var result=new List<AdminBeverageOption>();
        await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))result.Add(ReadBeverage(reader));return result;
    }
    public async Task<AdminBeverageOption> SaveBeverageOptionAsync(long productId,long? optionId,SaveBeverageOption value,CancellationToken ct)
    {
        var name=BeverageRules.ValidateName(value.Name);
        await using var db=await dataSource.OpenConnectionAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await EnsureBeverageAsync(db,tx,productId,ct);
        await using var command=new NpgsqlCommand(optionId is null?
            "INSERT INTO bebida_opciones(id_producto,nombre,disponible) VALUES(@product,@name,@available) RETURNING id_opcion_bebida,id_producto,nombre,disponible":
            "UPDATE bebida_opciones SET nombre=@name,disponible=@available WHERE id_producto=@product AND id_opcion_bebida=@id RETURNING id_opcion_bebida,id_producto,nombre,disponible",db,tx);
        command.Parameters.AddWithValue("product",productId);command.Parameters.AddWithValue("name",name);command.Parameters.AddWithValue("available",value.Available);
        if(optionId is not null)command.Parameters.AddWithValue("id",optionId.Value);
        try {
            AdminBeverageOption result;
            await using(var reader=await command.ExecuteReaderAsync(ct)) {
                if(!await reader.ReadAsync(ct))throw new ArgumentException("La opción no pertenece a esta bebida.");result=ReadBeverage(reader);
            }
            await tx.CommitAsync(ct);return result;
        } catch(PostgresException ex) when(ex.SqlState=="23505") {throw new ArgumentException("Ya existe una opción con ese nombre para esta presentación.");}
    }
    public async Task<AdminBeverageOption?> SetBeverageOptionAvailabilityAsync(long productId,long optionId,bool available,CancellationToken ct)
    {
        await using var db=await dataSource.OpenConnectionAsync(ct);await EnsureBeverageAsync(db,null,productId,ct);
        await using var command=new NpgsqlCommand("UPDATE bebida_opciones SET disponible=@available WHERE id_producto=@product AND id_opcion_bebida=@id RETURNING id_opcion_bebida,id_producto,nombre,disponible",db);
        command.Parameters.AddWithValue("product",productId);command.Parameters.AddWithValue("id",optionId);command.Parameters.AddWithValue("available",available);
        await using var reader=await command.ExecuteReaderAsync(ct);return await reader.ReadAsync(ct)?ReadBeverage(reader):null;
    }
}
