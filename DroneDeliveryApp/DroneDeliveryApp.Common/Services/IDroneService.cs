using DroneDeliveryApp.Common.DTOs;
using DroneDeliveryApp.Common.Models;
using DroneDeliveryApp.Common.Models.Enums;
using DroneDeliveryApp.Common.Models.Help;
using Microsoft.ServiceFabric.Services.Remoting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Services
{
    public interface IDroneService : IService
    {
        Task<OperationResult> CreateDroneAsync(Guid droneId, ZoneId zoneId);

        Task<Drone?> GetDroneAsync(Guid droneId);
        Task<List<Drone>> GetAllDronesAsync();
        Task<List<Drone>> GetAvailableDronesAsync();

        Task<DroneAssignmentResult> AssignDroneAsync(Guid txId, Guid orderId, ZoneId zoneId);
        Task<OperationResult> ReleaseDroneAsync(Guid txId, Guid orderId, ZoneId zoneId);

        Task<DroneAssignmentOperation?> GetAssignmentOperationAsync(Guid txId);
        Task<List<DroneAssignmentOperation>>GetAllAssignmentOperationsAsync();

        Task<bool> CheckConsistencyAsync();
        Task<OperationResult> ScheduleFlightAsync(FlightRequest request);
        Task<FlightState?> GetFlightStateAsync(Guid orderId,Guid txId);
    }
}
