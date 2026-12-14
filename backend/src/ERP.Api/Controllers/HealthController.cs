using ERP.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/health")]
public sealed class HealthController : ControllerBase
{
    private readonly ErpDbContext _db;

    public HealthController(ErpDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public IActionResult Get()
    {
        return Ok(new
        {
            status = "Healthy",
            service = "ERP API"
        });
    }

    [HttpGet("database")]
    public async Task<IActionResult> GetDatabase(
        CancellationToken cancellationToken)
    {
        var connected = await _db.Database.CanConnectAsync(
            cancellationToken);

        if (!connected)
        {
            return StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new
                {
                    status = "Unhealthy",
                    database = "Disconnected"
                });
        }

        return Ok(new
        {
            status = "Healthy",
            database = "Connected"
        });
    }
}
