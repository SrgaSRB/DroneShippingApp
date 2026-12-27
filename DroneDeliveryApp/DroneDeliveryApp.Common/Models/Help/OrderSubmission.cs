using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models.Help
{
    public class OrderSubmission
    {
        public Guid OrderId { get; set; }
        public Guid TxId { get; set; }

        public string UserId { get; set; } = string.Empty;
        public string IdempotencyKey { get; set; } = string.Empty;

        public Coordinate Destination { get; set; } = new Coordinate();

        public DateTime CreatedAtUtc { get; set; }

        public OrderSubmission Copy()
        {
            var copy = (OrderSubmission)MemberwiseClone();

            copy.Destination = new Coordinate
            {
                X = Destination.X,
                Y = Destination.Y
            };

            return copy;
        }
    }
}
