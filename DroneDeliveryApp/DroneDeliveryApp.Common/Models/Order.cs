using DroneDeliveryApp.Common.Models;
using DroneDeliveryApp.Common.Models.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Entities
{
    public class Order
    {
        public Guid OrderId { get; set; }
        public string UserId { get; set; } = string.Empty;

        public Coordinate Destination { get; set; } = null!;
        public ZoneId ZoneId { get; set; }

        public Guid? DroneId { get; set; }

        public decimal Price { get; set; }

        public decimal HeldAmount { get; set; }
        public decimal ChargedAmount { get; set; }
        public decimal RefundedAmount { get; set; }

        public OrderStatus Status { get; set; }
        public string Reason { get; set; } = string.Empty;

        public DateTimeOffset CreatedAtUtc { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }



        public Order Copy()
        {
            var copy = (Order)MemberwiseClone();

            if (Destination != null)
            {
                copy.Destination = new Coordinate
                {
                    X = Destination.X,
                    Y = Destination.Y
                };
            }

            return copy;
        }
    }
}
