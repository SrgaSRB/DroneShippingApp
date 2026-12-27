using System;
using System.Linq;
using System.Text;

namespace DroneDeliveryApp.Common.Helpers
{
    public static class IdempotencyKeyHelper
    {
        public static bool IsValidIdempotencyKey(string? key)
        {
            return !string.IsNullOrEmpty(key) && key.Length <= 128
                && key.All(c => c >= '!' && c <= '~' && c != ',');
        }

        public static Guid GenerateOrderId(string userId, string idempotencyKey)
        {
            string combinedString = $"{userId}:{idempotencyKey}";

            using (var sha256 = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hashBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(combinedString));
                return new Guid(hashBytes.Take(16).ToArray());
            }
        }
    }
}
