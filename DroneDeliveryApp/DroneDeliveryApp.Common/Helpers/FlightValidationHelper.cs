using DroneDeliveryApp.Common.Models;
using DroneDeliveryApp.Common.Models.Help;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Helpers
{
    public static class FlightValidationHelper
    {
        public static async Task<OperationResult> ValidateReservedRouteAsync(List<SectorReservation> reservations)
        {
            if (reservations == null || reservations.Count == 0)
            {
                return new OperationResult
                {
                    Success = false,
                    Reason = "Reservation list is empty."
                };
            }

            foreach (var reservation in reservations)
            {
                var airspaceService = ServiceProxyHelper.GetAirspaceServiceProxy(reservation.SectorId);

                var sector = await airspaceService.GetSectorAsync(reservation.SectorId);

                if (!sector.Reservations.TryGetValue(reservation.Slot, out var existingReservation))
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Reservation does not exist."
                    };
                }

                if (existingReservation.OrderId != reservation.OrderId ||
                    existingReservation.TxId != reservation.TxId ||
                    existingReservation.DroneId != reservation.DroneId ||
                    existingReservation.Attempt != reservation.Attempt ||
                    existingReservation.SectorId != reservation.SectorId ||
                    existingReservation.Slot != reservation.Slot)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Reservation conflict."
                    };
                }

                bool isClosed = sector.Closures.Any(c =>
                    reservation.Slot >= c.FromSlot &&
                    reservation.Slot <= c.ToSlot);

                if (isClosed)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = $"Sector {reservation.SectorId} is closed."
                    };
                }
            }

            return new OperationResult { Success = true };
        }

    }
}
