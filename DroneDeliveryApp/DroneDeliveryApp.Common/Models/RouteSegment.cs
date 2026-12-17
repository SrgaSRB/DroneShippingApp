using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    public class RouteSegment
    {
        public int SectorId { get; set; }
        public Coordinate Coordinate { get; set; } = new Coordinate();
        public long Slot { get; set; }
        public int SequenceNumber { get; set; }
    }
}
