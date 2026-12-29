using DroneDeliveryApp.Common.Models;
using DroneDeliveryApp.Common.Models.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.DTOs
{
    public class FlightRequest
    {
        public Guid OrderId { get; set; }
        public Guid TxId { get; set; }
        public Guid DroneId { get; set; }

        public ZoneId ZoneId { get; set; }

        public long DepartureSlot { get; set; }

        public List<SectorReservation> Reservations { get; set; } = new List<SectorReservation>();

        public FlightRequest Copy()
        {
            var copy = (FlightRequest)MemberwiseClone();
            copy.Reservations = Reservations.Select(r => r.Copy()).ToList();

            return copy;
        }
    }
}
