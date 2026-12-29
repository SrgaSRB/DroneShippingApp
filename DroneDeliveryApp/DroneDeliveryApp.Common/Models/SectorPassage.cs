using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    public class SectorPassage
    {
        public SectorReservation Reservation { get; set; } = null!;
        public DateTime EnteredAtUtc { get; set; }

        public SectorPassage Copy()
        {
            var copy = (SectorPassage)MemberwiseClone();
            copy.Reservation = Reservation.Copy();

            return copy;
        }
    }
}
