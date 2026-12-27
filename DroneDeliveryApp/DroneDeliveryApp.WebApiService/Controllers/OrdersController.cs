using DroneDeliveryApp.Common.DTOs;
using DroneDeliveryApp.Common.Help;
using DroneDeliveryApp.Common.Helpers;
using DroneDeliveryApp.Common.Models;
using DroneDeliveryApp.DroneDeliveryApp.Services;
using Microsoft.AspNetCore.Mvc;

namespace DroneDeliveryApp.DroneDeliveryApp.Controllers
{
    [ApiController]
    [Route("orders")]
    public class OrdersController : ControllerBase
    {
        private readonly ClientServiceProxies _proxies;

        public OrdersController(ClientServiceProxies proxies)
        {
            _proxies = proxies;
        }

        [HttpPost]
        public async Task<IActionResult> CreateOrderAsync([FromBody] CreateOrderRequest request)
        {
            var userId = UserSession.GetCurrentUserId(HttpContext);
            if (userId == null)
                return Unauthorized();

            if (!Request.Headers.TryGetValue("Idempotency-Key", out var keys)
                || keys.Count != 1
                || !IdempotencyKeyHelper.IsValidIdempotencyKey(keys[0]))
                return BadRequest(new { reason = "Missing or invalid Idempotency-Key." });

            if (request?.X == null || request.Y == null)
                return BadRequest(new { reason = "Both coordinates are required." });

            var destination = new Coordinate { X = request.X.Value, Y = request.Y.Value };

            if (!CoordinateHelper.IsValidDestination(destination))
                return BadRequest(new { reason = "Invalid destination." });

            string key = keys[0]!;
            var orderId = IdempotencyKeyHelper.GenerateOrderId(userId, key);

            var result = await _proxies.GetDeliveryOrchestratorProxy(orderId)
                .StartOrderAsync(orderId, userId, key, destination);

            if (result.IsConflict)
                return Conflict(result);

            if (!result.Success)
                return BadRequest(result);

            return Accepted("/orders/" + result.OrderId.ToString("D"), result);
        }

        [HttpGet("{orderId:guid}")]
        public async Task<IActionResult> GetOrderAsync(Guid orderId)
        {
            var userId = UserSession.GetCurrentUserId(HttpContext);
            if (userId == null)
                return Unauthorized();

            if (orderId == Guid.Empty)
                return NotFound();

            var order = await _proxies.GetOrderServiceProxy(userId)
                .GetOrderAsync(userId, orderId);

            if (order != null)
            {
                if (order.UserId != userId)
                    return NotFound();

                return Ok(order);
            }

            // U fazi 7 zahtev postoji pre nego što OrderService kreira narudžbinu.
            var submission = await _proxies.GetDeliveryOrchestratorProxy(orderId)
                .GetOrderSubmissionAsync(orderId, userId);

            if (submission == null)
                return NotFound();

            return Ok(new
            {
                submission.OrderId,
                submission.UserId,
                submission.Destination,
                status = "Created",
                reason = "Accepted; waiting for processing."
            });
        }

        [HttpGet]
        public async Task<IActionResult> GetUserOrdersAsync()
        {
            var userId = UserSession.GetCurrentUserId(HttpContext);
            if (userId == null)
                return Unauthorized();

            var orders = await _proxies.GetOrderServiceProxy(userId)
                .GetUserOrdersAsync(userId);

            return Ok(orders);
        }

        [HttpGet("price")]
        public IActionResult GetDeliveryPrice([FromQuery] int? x, [FromQuery] int? y)
        {
            if (!x.HasValue || !y.HasValue)
                return BadRequest(new { reason = "Both coordinates are required." });

            var destination = new Coordinate { X = x.Value, Y = y.Value };
            if (!CoordinateHelper.IsValidDestination(destination))
                return BadRequest(new { reason = "Invalid destination." });

            var zone = CoordinateHelper.GetZoneId(destination);
            var origin = CoordinateHelper.GetBaseCoordinate(zone);
            var distance = CoordinateHelper.GetManhattanDistance(origin, destination);
            var price = PriceHelper.CalculateDeliveryPrice(distance);

            return Ok(new
            {
                distance,
                price,
                priceInEuros = (decimal)price / DemoData.MoneyUnitsPerEuro
            });
        }
    }
}
