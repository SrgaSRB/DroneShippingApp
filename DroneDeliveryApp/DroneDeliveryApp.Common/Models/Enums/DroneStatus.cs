using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Entities.Enums
{
    public enum DroneStatus
    {
        Available,
        Assigned,   // rezervisan, nije jos poleteo
        Flying,
        Returning
    }
}
