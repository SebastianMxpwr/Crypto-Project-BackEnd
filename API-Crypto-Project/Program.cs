using Serilog;
using Serilog.Events;
using System.Diagnostics;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Debug()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.EventLog(
        source: "API-CRYPTO", // Nombre que aparecerá en el Visor de eventos
        logName: "API-CRYPTO-Logs",       // Carpeta en el Event Viewer
        manageEventSource: true)      // Crea la fuente si no existe
    .CreateLogger();

try
{
    Log.Information("INCIANDO SERVICIO WEB API_CRYPTO");
    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog();

    // Servicios
    builder.Services.AddControllers();
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();

    var app = builder.Build();

    // Middleware
    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();  // Genera /swagger/v1/swagger.json
        app.UseSwaggerUI(c =>
        {
            c.SwaggerEndpoint("/swagger/v1/swagger.json", "API-CRYPTO v1");
            c.RoutePrefix = string.Empty; // Swagger en la raíz (http://localhost:xxxx/)
        });
    }

    var allowedOrigins = new[] {
        "http://localhost:4200"
    };

    app.UseCors(policy => policy
        .WithOrigins(allowedOrigins)
        .AllowCredentials()
        .AllowAnyHeader()
        .AllowAnyMethod()
    );

    app.UseHttpsRedirection();
    app.UseAuthorization();
    app.MapControllers();

    Log.Information("API CONFIGURADA Y LISTA PARA INICIAR");
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "LA API FALLÖ AL INCIAR O CONFIGURAR");
}
finally
{
    Log.CloseAndFlush();
}
