using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models.Enums
{
    public enum PaymentOperationType
    {
        Hold,
        ReleaseHold,
        Charge,
        Refund,
        StormRefund
    }
}
