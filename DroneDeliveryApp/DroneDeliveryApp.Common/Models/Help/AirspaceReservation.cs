using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Entities.Help
{
    public class AirspaceReservation
    {
        public Guid TxId { get; set; }

        public int SectorId { get; set; }
        public long Slot { get; set; }

        public Guid OrderId { get; set; }
        public Guid DroneId { get; set; }
    }
}
