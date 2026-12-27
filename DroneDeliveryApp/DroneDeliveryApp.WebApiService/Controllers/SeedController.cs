using System;
using System.Net;
using DroneDeliveryApp.DroneDeliveryApp.Services;
using Microsoft.AspNetCore.Mvc;

namespace DroneDeliveryApp.DroneDeliveryApp.Controllers
{
    [ApiController]
    [Route("admin/seed")]
    public class SeedController : ControllerBase
    {
        private readonly SeedService _seed;
        private readonly IConfiguration _configuration;

        private readonly IWebHostEnvironment _environment;

        public SeedController(SeedService seed, IConfiguration configuration, IWebHostEnvironment environment)
        {
            _seed = seed;
            _configuration = configuration;
            _environment = environment;
        }

        [HttpPost]
        public async Task<IActionResult> SeedAsync()
        {
            if (!IsSeedAllowed())
                return NotFound();

            var result = await _seed.SeedAsync();
            if (!result.Success)
                return Conflict(result);

            return Ok(result);
        }

        [HttpGet("status")]
        public async Task<IActionResult> CheckSeedAsync()
        {
            if (!IsSeedAllowed())
                return NotFound();

            return Ok(await _seed.CheckSeedAsync());
        }

        private bool IsSeedAllowed()
        {
            var enabled = string.Equals(_configuration["Seed:Enabled"], "true",
                StringComparison.OrdinalIgnoreCase);
            var ip = HttpContext.Connection.RemoteIpAddress;

            if (ip != null && ip.IsIPv4MappedToIPv6)
                ip = ip.MapToIPv4();

            return _environment.IsDevelopment() && enabled && ip != null && IPAddress.IsLoopback(ip);
        }
    }
}
