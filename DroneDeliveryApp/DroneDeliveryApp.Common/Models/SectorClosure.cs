using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    // Interval tokom kojeg je sektor zatvoren ZBOG OLUJE
    public class SectorClosure
    {
        public Guid Id { get; set; }

        public int SectorId { get; set; }

        public long FromSlot { get; set; }

        public long ToSlot { get; set; }


        public SectorClosure Copy()
        {
            return (SectorClosure)MemberwiseClone();
        }
    }
}
