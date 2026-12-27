using DroneDeliveryApp.Common.Models.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    public class ReservationOperation
    {
        public SectorReservation Reservation { get; set; } = new SectorReservation();

        public ReservationStatus Status { get; set; }

        public string Reason { get; set; } = string.Empty;


        public ReservationOperation Copy()
        {
            var copy = (ReservationOperation)MemberwiseClone();

            copy.Reservation = Reservation.Copy();

            return copy;
        }
    }
}
