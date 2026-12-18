using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Consts
{
    public static class WorldConstants
    {
        public const int GridSize = 10;
        public const int ZoneSize = 5;
        public const int DronesPerZone = 3;
        public const int MaxReservationAttempts = 3;

        public const decimal BasePrice = 3.00m;
        public const decimal PricePerSector = 0.30m;
    }
}
