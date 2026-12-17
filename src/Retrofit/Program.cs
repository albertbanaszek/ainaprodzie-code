using Retrofit.Platform;

var builder = WebApplication.CreateBuilder(args);
Database.Add(builder.Services, builder.Configuration);
builder.Services.ConfigureHttpJsonOptions(Json.Configure);

var app = builder.Build();
app.Run();

internal partial class Program;
