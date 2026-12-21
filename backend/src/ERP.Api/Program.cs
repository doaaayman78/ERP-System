using ERP.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddInfrastructure(builder.Configuration);

var app = builder.Build();

app.MapControllers();

app.Run();

// Exposes the implicit Program class to WebApplicationFactory<Program> in ERP.IntegrationTests.
public partial class Program { }
