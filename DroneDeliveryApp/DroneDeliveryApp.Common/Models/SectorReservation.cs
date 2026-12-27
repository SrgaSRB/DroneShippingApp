using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    // Rezervacija sektora za određeni slot, dron i narudžbu
    public class SectorReservation
    {
        public Guid TxId { get; set; }

        public Guid OrderId { get; set; }

        public Guid DroneId { get; set; }

        public int SectorId { get; set; }   // range 0-99

        public long Slot { get; set; }

        public int Attempt { get; set; }    // redni broj possaja, range 1 - 3


        public SectorReservation Copy()
        {
            return (SectorReservation)MemberwiseClone();
        }
    }
}
