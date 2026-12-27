using DroneDeliveryApp.DroneDeliveryApp.Models;
using DroneDeliveryApp.DroneDeliveryApp.Services;
using Microsoft.AspNetCore.Mvc;

namespace DroneDeliveryApp.DroneDeliveryApp.Controllers
{
    [ApiController]
    [Route("users")]
    public class UsersController : ControllerBase
    {
        private readonly ClientServiceProxies _proxies;

        public UsersController(ClientServiceProxies proxies)
        {
            _proxies = proxies;
        }

        [HttpGet]
        public IActionResult GetUsers()
        {
            return Ok(DemoData.UserIds);
        }

        [HttpPost("select")]
        public async Task<IActionResult> SelectUserAsync([FromBody] SelectUserRequest request)
        {
            if (request == null || !DemoData.UserIds.Contains(request.UserId))
                return BadRequest(new { reason = "Invalid user ID." });

            var account = await _proxies.GetOrderServiceProxy(request.UserId)
                .GetUserAccountAsync(request.UserId);

            if (account == null)
                return NotFound(new { reason = "User is not initialized. Run seed first." });

            UserSession.SelectUser(HttpContext, request.UserId);
            return Ok(new { userId = request.UserId });
        }

        [HttpGet("me")]
        public async Task<IActionResult> GetCurrentUserAsync()
        {
            var userId = UserSession.GetCurrentUserId(HttpContext);
            if (userId == null)
                return Unauthorized();

            var account = await _proxies.GetOrderServiceProxy(userId)
                .GetUserAccountAsync(userId);

            if (account == null)
                return NotFound();

            return Ok(account);
        }

        [HttpPost("logout")]
        public IActionResult Logout()
        {
            UserSession.Logout(HttpContext);
            return NoContent();
        }
    }
}
