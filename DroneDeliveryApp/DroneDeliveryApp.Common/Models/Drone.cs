using DroneDeliveryApp.Common.Entities.Enums;
using DroneDeliveryApp.Common.Models.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    public class Drone
    {
        public Guid Id { get; set; }

        public ZoneId ZoneId { get; set; }

        public DroneStatus Status { get; set; }

        public Guid? AssignedOrderId { get; set; }  // The order that the drone is currently assigned to, if any

        public Guid? AssignmentTxId { get; set; }   // The transaction ID of the assignment operation, if any


        public Drone Copy()
        {
            return (Drone)MemberwiseClone();
        }
    }
}
