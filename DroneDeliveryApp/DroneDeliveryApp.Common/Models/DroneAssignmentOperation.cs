using DroneDeliveryApp.Common.Models.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    public class DroneAssignmentOperation
    {
        public Guid TxId { get; set; }

        public Guid OrderId { get; set; }

        public ZoneId ZoneId { get; set; }

        public Guid? DroneId { get; set; }

        public DroneAssignmentStatus Status { get; set; }

        public string Reason { get; set; } = string.Empty;


        public DroneAssignmentOperation Copy()
        {
            return (DroneAssignmentOperation)MemberwiseClone();
        }
    }
}
