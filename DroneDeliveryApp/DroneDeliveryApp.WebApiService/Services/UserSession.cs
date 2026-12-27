using Microsoft.AspNetCore.Http;

namespace DroneDeliveryApp.DroneDeliveryApp.Services
{
    public static class UserSession
    {
        private const string UserIdKey = "UserId";

        public static string? GetCurrentUserId(HttpContext context)
        {
            return context.Session.GetString(UserIdKey);
        }

        public static void SelectUser(HttpContext context, string userId)
        {
            context.Session.SetString(UserIdKey, userId);
        }

        public static void Logout(HttpContext context)
        {
            context.Session.Remove(UserIdKey);
        }
    }
}
