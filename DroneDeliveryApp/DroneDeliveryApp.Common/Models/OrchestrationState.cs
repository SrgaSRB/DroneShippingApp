using DroneDeliveryApp.Common.DTOs;
using DroneDeliveryApp.Common.Models.Enums;
using DroneDeliveryApp.Common.Models.Help;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    public class OrchestrationState
    {
        public OrderSubmission Request { get; set; } = null!;

        public OrchestrationStep Step { get; set; }

        public DateTime UpdatedAtUtc { get; set; }

        public ZoneId? ZoneId { get; set; }

        public Guid? DroneId { get; set; }

        public TransactionStatus? PaymentStatus { get; set; }

        public int Attempt { get; set; }

        public long? DepartureSlot { get; set; }

        public List<SectorReservation> PlannedReservations{ get; set; } = new List<SectorReservation>();

        public List<SectorReservation> ConfirmedReservations{ get; set; } = new List<SectorReservation>();

        public OrderStatus? FailureStatus { get; set; }

        public DateTime? TookOffAtUtc { get; set; }

        public string Reason { get; set; } = string.Empty;

        public OrchestrationState Copy()
        {
            var copy = (OrchestrationState)MemberwiseClone();

            copy.Request = Request.Copy();

            copy.PlannedReservations = PlannedReservations.Select(r => r.Copy()).ToList();
            copy.ConfirmedReservations = ConfirmedReservations.Select(r => r.Copy()).ToList();

            return copy;
        }
    }
}
