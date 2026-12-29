using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models.Enums
{
    public enum OrchestrationStep
    {
        Accepted = 0,       // zahtev prihvacen, novac nije blokiran
        OrderHeld = 1,      // kreirana narudzbina, blokiran novac
        DroneAssigned = 2,  // dodeljen dron
        ReservingRoute = 3, // rezervacija rute zapoceta
        RouteReserved = 4,  // rezervacija rute zavrsena
        Charging = 5,       // naplata novca zapoceta
        ReadyForTakeoff = 6,// narudzbina placena, ceka se poletanje

        Compensating = 7,   // kompenzacija u toku
        Rejected = 8,       // narudzbina odbijena, kompenzacija zavrsena
        Cancelled = 9,       // narudzbina otkazana, kompenzacija zavrsena

        SchedulingFlight,
        WaitingForTakeoff,
        Flying,
        Returning,
        Completed,
        RecoveryRequired
    }
}
