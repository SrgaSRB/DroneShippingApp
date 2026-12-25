using DroneDeliveryApp.Common.Models.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Transactions;

namespace DroneDeliveryApp.Common.Models
{
    public class PaymentOperation
    {
        public Guid TxId { get; set; }
        public Guid OrderId { get; set; }
        public string UserId { get; set; } = string.Empty;
        public Enums.TransactionStatus TransactionStatus { get; set; }


        public Guid? RelatedTxId { get; set; } // for storm refound 

        public decimal Amount { get; set; }

        public PaymentOperationType Type { get; set; }
        public OperationStatus Status { get; set; }

        public string Reason { get; set; } = string.Empty;

        public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

        public PaymentOperation Copy()
        {
            return (PaymentOperation)MemberwiseClone();
        }
    }
}
