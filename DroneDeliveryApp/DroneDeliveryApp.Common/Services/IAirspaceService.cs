using DroneDeliveryApp.Common.Models;
using DroneDeliveryApp.Common.Models.Help;
using Microsoft.ServiceFabric.Services.Remoting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Services
{
    public interface IAirspaceService : IService
    {
        //Task ReserveSlotAsync();
        //Task ReleaseSlotAsync();

        Task<SectorState> GetSectorAsync(int sectorId);
        Task<SectorReservation?> GetReservationAsync(int sectorId, long slot);
        Task<List<SectorReservation>> GetSectorReservationsAsync(int sectorId);
        Task<List<SectorReservation>> GetAllReservationsAsync();

        Task<bool> IsSlotReservedAsync (int sectorId, long slot);
        Task<bool> IsSectorClosedAsync(int sectorId, long slot);
        Task<bool> IsSlotAvailableAsync(int sectorId, long slot);

        Task<ReservationResult> ReserveSlotAsync(SectorReservation reservation);
        Task<OperationResult> ReleaseSlotAsync(SectorReservation reservation);

        Task<ReservationOperation?> GetReservationOperationAsync(Guid txId, int attempt, int sectorId);
        Task<List<ReservationOperation>> GetAllReservationOperationsAsync();

        Task<bool> CheckConsistencyAsync();
        Task<OperationResult> ConfirmSectorEntryAsync(SectorReservation reservation);
    }
}
