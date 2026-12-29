using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models.Enums
{
    public enum FlightStatus
    {
        Scheduled = 0,
        Flying = 1,
        Returning = 2,
        Completed = 3,
        CancelledBeforeTakeoff = 4,
        RecoveryRequired = 5
    }
}
