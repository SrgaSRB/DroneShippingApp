using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models.Help
{
    public class PaymentResult : OperationResult
    {
        public Guid TxId { get; set; }
        public Guid OrderId { get; set; }
        public decimal Amount { get; set; }
    }
}
