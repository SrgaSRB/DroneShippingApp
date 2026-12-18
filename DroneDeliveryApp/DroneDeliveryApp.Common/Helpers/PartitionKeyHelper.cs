using DroneDeliveryApp.Common.Models.Enums;
using Microsoft.ServiceFabric.Services.Client;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Help
{
    public static class PartitionKeyHelper
    {
        private const ulong FnvOffset = 14695981039346656037UL;
        private const ulong FnvPrime = 1099511628211UL;

        // TO DO, dodati metode za parcionisanje svakog servisa

        public static ServicePartitionKey GetUserPartitionKey(string userId)
        {
            return new ServicePartitionKey(Fnv1a64(userId));
        }

        public static ServicePartitionKey GetOrderPartitionKey(Guid orderId)
        {
            return new ServicePartitionKey(Fnv1a64(orderId.ToString("D")));
        }

        public static ServicePartitionKey GetSectorPartitionKey(int sectorId)
        {
            return new ServicePartitionKey(
                Fnv1a64(sectorId.ToString(CultureInfo.InvariantCulture)));
        }

        public static ServicePartitionKey GetDronePartitionKey(ZoneId zoneId)
        {
            return new ServicePartitionKey(zoneId.ToString());
        }

        public static long Fnv1a64(string value)
        {
            if (value == null)
                throw new ArgumentNullException(nameof(value));

            // Zbog prekoracenja opsega ulong tipa
            unchecked
            {
                ulong hash = FnvOffset;

                foreach (byte b in Encoding.UTF8.GetBytes(value))
                {
                    hash ^= b;
                    hash *= FnvPrime;
                }

                return (long)Mix(hash);
            }
        }

        private static ulong Mix(ulong h)
        {
            h ^= h >> 33; h *= 0xff51afd7ed558ccdUL;
            h ^= h >> 33; h *= 0xc4ceb9fe1a85ec53UL;
            return h ^ (h >> 33);
        }
    }
}
