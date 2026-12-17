using DroneDeliveryApp.Common.Models.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    public class FlightPlan
    {
        public ZoneId ZoneId { get; set; }
        public Coordinate BaseCoordinate { get; set; } = new Coordinate();
        public Coordinate Destination { get; set; } = new Coordinate();
        public List<RouteSegment> Segments { get; set; } = new List<RouteSegment>();

        public long DepartureSlot { get; set; }
        public long DeliverySlot { get; set; }
        public long AvailableFromSlot { get; set; }

        public decimal Price { get; set; }
    }
}
