namespace KameronSushi.Application.Admin;
public sealed record AdminBeverageOption(long Id,long ProductId,string Name,bool Available);
public sealed record SaveBeverageOption(string Name,bool Available=true);
