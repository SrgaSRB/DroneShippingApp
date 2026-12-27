using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    // Stanje jednog sektora 
    public class SectorState
    {
        public int SectorId { get; set; }

        // key = slot
        public Dictionary<long, SectorReservation> Reservations { get; set; } = new Dictionary<long, SectorReservation>();

        public List<SectorClosure> Closures { get; set; } = new List<SectorClosure>();


        public SectorState Copy()
        {
            return new SectorState
            {
                SectorId = SectorId,

                Reservations = Reservations.ToDictionary(
                    r => r.Key,
                    r => r.Value.Copy()),

                Closures = Closures
                    .Select(c => c.Copy())
                    .ToList()
            };
        }
    }
}
