using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Helpers
{
    public static class PriceHelper
    {
        private const decimal BasePrice = 3.00m;
        private const decimal PricePerSector = 0.30m;

        public static decimal CalculateDeliveryPrice(int sectorCount)
        {
            if (sectorCount < 1 || sectorCount > 4)
            {
                throw new ArgumentOutOfRangeException(nameof(sectorCount));
            }

            return BasePrice + sectorCount * PricePerSector;
        }
    }
}
