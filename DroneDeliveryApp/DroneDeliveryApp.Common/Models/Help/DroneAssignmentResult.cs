using DroneDeliveryApp.Common.Models.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models.Help
{
    public class DroneAssignmentResult : OperationResult
    {
        public Guid TxId { get; set; }

        public Guid OrderId { get; set; }

        public Guid? DroneId { get; set; }

        public ZoneId ZoneId { get; set; }
    }
}
