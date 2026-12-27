using System;
using System.Collections.Generic;
using System.Linq;
using DroneDeliveryApp.Common.Models.Enums;

namespace DroneDeliveryApp.DroneDeliveryApp.Services
{
    public static class DemoData
    {
        // PriceHelper i UserAccount koriste evre.
        public const int MoneyUnitsPerEuro = 1;

        public static IReadOnlyList<string> UserIds { get; } =
            Enumerable.Range(0, 11).Select(i => "user" + i).ToList().AsReadOnly();

        public static IReadOnlyList<ZoneId> Zones { get; } =
            Array.AsReadOnly(new[] { (ZoneId)1, (ZoneId)2, (ZoneId)3, (ZoneId)4 });

        public static int GetInitialBalance(string userId)
        {
            return (userId == "user0" ? 1 : 100) * MoneyUnitsPerEuro;
        }

        public static Guid GetSeedDroneId(ZoneId zoneId, int droneNumber)
        {
            if (!Zones.Contains(zoneId) || droneNumber < 1 || droneNumber > 3)
                throw new ArgumentOutOfRangeException(nameof(droneNumber));

            return new Guid((int)zoneId, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)droneNumber);
        }
    }
}
