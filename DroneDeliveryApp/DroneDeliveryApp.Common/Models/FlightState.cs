using DroneDeliveryApp.Common.DTOs;
using DroneDeliveryApp.Common.Models.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    public class FlightState
    {
        public FlightRequest Request { get; set; } = new FlightRequest();

        public FlightStatus Status { get; set; }

        public long DeliverySlot { get; set; }

        public long AvailableFromSlot { get; set; }

        public int NextSegmentIndex { get; set; }

        public int ReleasedSegmentCount { get; set; }

        public DateTime? TookOffAtUtc { get; set; }

        public DateTime? DeliveredAtUtc { get; set; }

        public DateTime? ReturnedAtUtc { get; set; }

        public string Reason { get; set; } = string.Empty;

        public FlightState Copy()
        {
            var copy = (FlightState)MemberwiseClone();
            copy.Request = Request.Copy();

            return copy;
        }
    }
}
