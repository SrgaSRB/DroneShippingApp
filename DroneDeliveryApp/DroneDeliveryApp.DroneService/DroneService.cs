using DroneDeliveryApp.Common.DTOs;
using DroneDeliveryApp.Common.Entities.Enums;
using DroneDeliveryApp.Common.Help;
using DroneDeliveryApp.Common.Helpers;
using DroneDeliveryApp.Common.Models;
using DroneDeliveryApp.Common.Models.Enums;
using DroneDeliveryApp.Common.Models.Help;
using DroneDeliveryApp.Common.Services;
using Microsoft.ServiceFabric.Data;
using Microsoft.ServiceFabric.Data.Collections;
using Microsoft.ServiceFabric.Services.Communication.Runtime;
using Microsoft.ServiceFabric.Services.Remoting.Runtime;
using Microsoft.ServiceFabric.Services.Runtime;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Fabric;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DroneDeliveryApp.DroneService
{
    internal sealed class DroneService : StatefulService, IDroneService
    {
        private const string DronesDictionaryName = "Drones";
        private const string AssignmentOperationsDictionaryName = "AssignmentOperations";
        private const string FlightsDictionaryName = "Flights";
        private const int DronesPerZone = 3;

        private readonly int _slotDurationSeconds;

        public DroneService(StatefulServiceContext context)
            : base(context)
        {
            var config = context.CodePackageActivationContext
                .GetConfigurationPackageObject("Config");

            _slotDurationSeconds = int.Parse(
                config.Settings.Sections["DeliverySettings"]
                    .Parameters["SlotDurationSeconds"].Value,
                CultureInfo.InvariantCulture);

            if (_slotDurationSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(_slotDurationSeconds));
        }

        protected override IEnumerable<ServiceReplicaListener> CreateServiceReplicaListeners()
        {
            return this.CreateServiceRemotingReplicaListeners();
        }

        protected override async Task RunAsync(CancellationToken cancellationToken)
        {
            // Ne cuva se u Reliable Dictionary-ju. Nova primarna replika
            // ne sme naknadno da pokrene poletanje koje je vec propusteno.
            var flightsReadyForTakeoff = new HashSet<Guid>();

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var orderIds = await GetActiveFlightIdsAsync(cancellationToken);

                    foreach (var orderId in orderIds)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        try
                        {
                            await ProcessFlightAsync(orderId, flightsReadyForTakeoff, cancellationToken);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            Trace.TraceError("Flight {0}: {1}", orderId, ex);
                        }
                    }

                    flightsReadyForTakeoff.IntersectWith(orderIds);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Trace.TraceError("Flight loop: {0}", ex);
                }

                await Task.Delay(250, cancellationToken);
            }
        }


        public async Task<OperationResult> CreateDroneAsync(Guid droneId, ZoneId zoneId)
        {
            if (droneId == Guid.Empty)
                return Failure("Drone ID cannot be empty.");

            if (!IsValidZone(zoneId))
                return Failure("Invalid zone or partition.");

            var dronesDictionary = await GetDronesDictionaryAsync();

            var drone = new Drone
            {
                Id = droneId,
                ZoneId = zoneId,
                Status = DroneStatus.Available,
                AssignedOrderId = null,
                AssignmentTxId = null
            };

            using (var tx = StateManager.CreateTransaction())
            {
                bool added = await dronesDictionary.TryAddAsync(tx, droneId, drone);

                if (!added)
                {
                    var existing = await dronesDictionary.TryGetValueAsync(tx, droneId);

                    return existing.HasValue &&
                           existing.Value.Id == droneId &&
                           existing.Value.ZoneId == zoneId
                        ? Success("Drone already exists.")
                        : Failure("Drone ID conflict.");
                }

                await tx.CommitAsync();

                return Success("Drone created successfully.");
            }
        }

        public async Task<Drone?> GetDroneAsync(Guid droneId)
        {
            if (droneId == Guid.Empty)
                return null;

            var dronesDictionary = await GetDronesDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var result = await dronesDictionary.TryGetValueAsync(tx, droneId);

                return result.HasValue ? result.Value.Copy() : null;
            }
        }

        public async Task<List<Drone>> GetAllDronesAsync()
        {
            var dronesDictionary = await GetDronesDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var drones = await ReadAllValuesAsync(dronesDictionary, tx);

                return drones.Select(d => d.Copy()).ToList();
            }
        }

        public async Task<List<Drone>> GetAvailableDronesAsync()
        {
            var drones = await GetAllDronesAsync();

            return drones
                .Where(d => d.Status == DroneStatus.Available)
                .ToList();
        }

        // DRONE ASSIGNMENT

        public async Task<DroneAssignmentResult> AssignDroneAsync(Guid txId, Guid orderId, ZoneId zoneId)
        {
            if (txId == Guid.Empty || orderId == Guid.Empty)
                return AssignmentFailure(txId, orderId, zoneId, "Invalid transaction or order ID.");

            if (!IsValidZone(zoneId))
                return AssignmentFailure(txId, orderId, zoneId, "Invalid zone or partition.");

            var assignmentOperationsDictionary = await GetAssignmentOperationsDictionaryAsync();
            var dronesDictionary = await GetDronesDictionaryAsync();

            var droneIds = (await GetAllDronesAsync())
                .Select(d => d.Id)
                .OrderBy(id => id)
                .ToList();

            using (var tx = StateManager.CreateTransaction())
            {
                // Impodentnost 
                var existingResult = await assignmentOperationsDictionary.TryGetValueAsync(tx, txId, LockMode.Update);

                if (existingResult.HasValue)
                {
                    var existingOperation = existingResult.Value;

                    if (existingOperation.OrderId != orderId ||
                        existingOperation.ZoneId != zoneId)
                    {
                        return AssignmentFailure(txId, orderId, zoneId, "Assignment transaction conflict.");
                    }

                    return AssignmentResultFromOperation(existingOperation);
                }

                var drones = new List<Drone>();

                foreach (var droneId in droneIds)
                {
                    var droneResult = await dronesDictionary.TryGetValueAsync(tx, droneId, LockMode.Update);

                    if (droneResult.HasValue && droneResult.Value.ZoneId == zoneId)
                        drones.Add(droneResult.Value);
                }

                // Jedna narudžba ne sme dobiti dva drona ni uz drugi TxId.
                bool alreadyAssigned = drones.Any(d => d.AssignedOrderId == orderId);

                var droneToAssign = alreadyAssigned
                    ? null
                    : drones.FirstOrDefault(d =>
                        d.Status == DroneStatus.Available &&
                        !d.AssignedOrderId.HasValue &&
                        !d.AssignmentTxId.HasValue);

                if (droneToAssign == null)
                {
                    var rejectedOperation = new DroneAssignmentOperation
                    {
                        TxId = txId,
                        OrderId = orderId,
                        ZoneId = zoneId,
                        DroneId = null,
                        Status = DroneAssignmentStatus.Rejected,
                        Reason = alreadyAssigned
                            ? "Order already has an assigned drone."
                            : "No available drones."
                    };

                    await assignmentOperationsDictionary.AddAsync(tx, txId, rejectedOperation);

                    await tx.CommitAsync();

                    return AssignmentResultFromOperation(rejectedOperation);
                }

                var updatedDrone = droneToAssign.Copy();

                updatedDrone.Status = DroneStatus.Assigned;
                updatedDrone.AssignedOrderId = orderId;
                updatedDrone.AssignmentTxId = txId;

                var assignmentOperation = new DroneAssignmentOperation
                {
                    TxId = txId,
                    OrderId = orderId,
                    ZoneId = zoneId,
                    DroneId = updatedDrone.Id,
                    Status = DroneAssignmentStatus.Assigned,
                    Reason = "Drone assigned successfully."
                };

                await dronesDictionary.SetAsync(tx, updatedDrone.Id, updatedDrone);
                await assignmentOperationsDictionary.AddAsync(tx, txId, assignmentOperation);

                await tx.CommitAsync();

                return AssignmentResultFromOperation(assignmentOperation);
            }
        }

        public async Task<OperationResult> ReleaseDroneAsync(Guid txId, Guid orderId, ZoneId zoneId)
        {
            if (txId == Guid.Empty || orderId == Guid.Empty)
                return Failure("Invalid transaction or order ID.");

            if (!IsValidZone(zoneId))
                return Failure("Invalid zone or partition.");

            var assignmentOperationsDictionary = await GetAssignmentOperationsDictionaryAsync();
            var dronesDictionary = await GetDronesDictionaryAsync();
            var flightsDictionary = await GetFlightsDictionaryAsync();


            using (var tx = StateManager.CreateTransaction())
            {
                var existingResult = await assignmentOperationsDictionary.TryGetValueAsync(tx, txId, LockMode.Update);

                // Tombstone
                if (!existingResult.HasValue)
                {
                    var cancelledOperation = new DroneAssignmentOperation
                    {
                        TxId = txId,
                        OrderId = orderId,
                        ZoneId = zoneId,
                        DroneId = null,
                        Status = DroneAssignmentStatus.Cancelled,
                        Reason = "Assignment cancelled before execution."
                    };

                    await assignmentOperationsDictionary.AddAsync(tx, txId, cancelledOperation);

                    await tx.CommitAsync();

                    return Success("Assignment cancelled.");
                }

                var assignment = existingResult.Value;

                if (assignment.OrderId != orderId ||
                    assignment.ZoneId != zoneId)
                {
                    return Failure("Assignment transaction conflict.");
                }

                if (assignment.Status == DroneAssignmentStatus.Released ||
                    assignment.Status == DroneAssignmentStatus.Rejected ||
                    assignment.Status == DroneAssignmentStatus.Cancelled)
                {
                    return Success("No active assignment.");
                }

                if (assignment.Status != DroneAssignmentStatus.Assigned ||
                    !assignment.DroneId.HasValue)
                {
                    return Failure("Invalid assignment status.");
                }

                // Zaključavamo dron
                var droneResult = await dronesDictionary.TryGetValueAsync(tx, assignment.DroneId.Value, LockMode.Update);

                if (!droneResult.HasValue)
                    return Failure("Drone not found.");

                var drone = droneResult.Value;

                // Proveravamo da dron i dalje pripada upravo ovoj transakciji.
                if (drone.Id != assignment.DroneId.Value ||
                    drone.ZoneId != zoneId ||
                    drone.AssignedOrderId != orderId ||
                    drone.AssignmentTxId != txId)
                {
                    return Failure("Drone assignment conflict.");
                }

                if (drone.Status != DroneStatus.Assigned)
                    return Failure("Only an assigned drone can be released.");

                // Ako je let zakazan, otkazujemo ga u istoj transakciji.
                var flightResult = await flightsDictionary.TryGetValueAsync(tx, orderId, LockMode.Update);

                if (flightResult.HasValue)
                {
                    var flight = flightResult.Value;

                    if (flight.Request.TxId != txId ||
                        flight.Request.DroneId != drone.Id ||
                        flight.TookOffAtUtc.HasValue)
                        return Failure("Flight cannot be compensated.");

                    if (flight.Status == FlightStatus.Scheduled)
                    {
                        var cancelledFlight = flight.Copy();
                        cancelledFlight.Status = FlightStatus.CancelledBeforeTakeoff;
                        cancelledFlight.Reason = "Drone assignment released.";

                        await flightsDictionary.SetAsync(tx, orderId, cancelledFlight);
                    }
                    else if (flight.Status != FlightStatus.CancelledBeforeTakeoff)
                        return Failure("Flight cannot be compensated.");
                }

                var updatedDrone = drone.Copy();

                updatedDrone.Status = DroneStatus.Available;
                updatedDrone.AssignedOrderId = null;
                updatedDrone.AssignmentTxId = null;

                var updatedAssignment = assignment.Copy();

                updatedAssignment.Status = DroneAssignmentStatus.Released;
                updatedAssignment.Reason = "Drone released successfully.";

                await dronesDictionary.SetAsync(tx, updatedDrone.Id, updatedDrone);
                await assignmentOperationsDictionary.SetAsync(tx, txId, updatedAssignment);

                await tx.CommitAsync();

                return Success("Drone released successfully.");
            }
        }

        // ASSIGNMENT INFORMATION

        public async Task<DroneAssignmentOperation?> GetAssignmentOperationAsync(Guid txId)
        {
            var assignmentOperationsDictionary = await GetAssignmentOperationsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var result = await assignmentOperationsDictionary.TryGetValueAsync(tx, txId);

                return result.HasValue ? result.Value.Copy() : null;
            }
        }

        public async Task<List<DroneAssignmentOperation>> GetAllAssignmentOperationsAsync()
        {
            var assignmentOperationsDictionary = await GetAssignmentOperationsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var operations = await ReadAllValuesAsync(assignmentOperationsDictionary, tx);

                return operations.Select(o => o.Copy()).ToList();
            }
        }

        // CONSISTENCY CHECK (current partition, after seed)

        public async Task<bool> CheckConsistencyAsync()
        {
            var dronesDictionary = await GetDronesDictionaryAsync();
            var assignmentOperationsDictionary = await GetAssignmentOperationsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var drones = await ReadAllValuesAsync(dronesDictionary, tx);
                var operations = await ReadAllValuesAsync(assignmentOperationsDictionary, tx);

                if (drones.Count != DronesPerZone ||
                    drones.Any(d => d.Id == Guid.Empty || !IsValidZone(d.ZoneId)) ||
                    drones.Select(d => d.Id).Distinct().Count() != drones.Count)
                {
                    return false;
                }

                var activeOperations = operations
                    .Where(o => o.Status == DroneAssignmentStatus.Assigned)
                    .ToList();

                // Najviše jedna aktivna dodela po dronu i po narudžbi.
                if (activeOperations.GroupBy(o => o.DroneId).Any(g => g.Count() > 1) ||
                    activeOperations.GroupBy(o => o.OrderId).Any(g => g.Count() > 1))
                {
                    return false;
                }

                foreach (var drone in drones)
                {
                    if (drone.Status == DroneStatus.Available)
                    {
                        if (drone.AssignedOrderId.HasValue ||
                            drone.AssignmentTxId.HasValue ||
                            activeOperations.Any(o => o.DroneId == drone.Id))
                        {
                            return false;
                        }

                        continue;
                    }

                    // Flying i Returning
                    if (drone.Status != DroneStatus.Assigned &&
                        drone.Status != DroneStatus.Flying &&
                        drone.Status != DroneStatus.Returning)
                    {
                        return false;
                    }

                    if (!drone.AssignedOrderId.HasValue ||
                        drone.AssignedOrderId == Guid.Empty ||
                        !drone.AssignmentTxId.HasValue ||
                        drone.AssignmentTxId == Guid.Empty)
                    {
                        return false;
                    }

                    if (!activeOperations.Any(o =>
                        o.TxId == drone.AssignmentTxId &&
                        o.OrderId == drone.AssignedOrderId &&
                        o.DroneId == drone.Id &&
                        o.ZoneId == drone.ZoneId))
                    {
                        return false;
                    }
                }

                // Proverava suprotan smer
                foreach (var operation in operations)
                {
                    if (operation.TxId == Guid.Empty ||
                        operation.OrderId == Guid.Empty ||
                        !IsValidZone(operation.ZoneId))
                    {
                        return false;
                    }

                    switch (operation.Status)
                    {
                        case DroneAssignmentStatus.Assigned:
                            if (!operation.DroneId.HasValue ||
                                !drones.Any(d =>
                                    d.Id == operation.DroneId &&
                                    d.AssignedOrderId == operation.OrderId &&
                                    d.AssignmentTxId == operation.TxId &&
                                    d.ZoneId == operation.ZoneId &&
                                    d.Status != DroneStatus.Available))
                            {
                                return false;
                            }
                            break;

                        case DroneAssignmentStatus.Released:
                            // Istorijski DroneId ostaje, čak i ako dron sada ima drugu dodelu.
                            if (!operation.DroneId.HasValue ||
                                !drones.Any(d => d.Id == operation.DroneId &&
                                                 d.ZoneId == operation.ZoneId))
                            {
                                return false;
                            }
                            break;

                        case DroneAssignmentStatus.Rejected:
                        case DroneAssignmentStatus.Cancelled:
                            if (operation.DroneId.HasValue)
                                return false;
                            break;

                        default:
                            return false;
                    }
                }

                return true;
            }
        }


        // PRIVATE HELPERS

        private bool IsValidZone(ZoneId zoneId)
        {
            return Enum.IsDefined(typeof(ZoneId), zoneId) &&
                   Partition.PartitionInfo is NamedPartitionInformation partition &&
                   partition.Name == zoneId.ToString();
        }

        private static OperationResult Success(string reason)
        {
            return new OperationResult
            {
                Success = true,
                Reason = reason
            };
        }

        private static OperationResult Failure(string reason)
        {
            return new OperationResult
            {
                Success = false,
                Reason = reason
            };
        }

        private static DroneAssignmentResult AssignmentFailure(Guid txId, Guid orderId, ZoneId zoneId, string reason)
        {
            return new DroneAssignmentResult
            {
                Success = false,
                TxId = txId,
                OrderId = orderId,
                ZoneId = zoneId,
                DroneId = null,
                Reason = reason
            };
        }

        private static DroneAssignmentResult AssignmentResultFromOperation(DroneAssignmentOperation operation)
        {
            bool success = operation.Status == DroneAssignmentStatus.Assigned;

            return new DroneAssignmentResult
            {
                Success = success,
                TxId = operation.TxId,
                OrderId = operation.OrderId,
                ZoneId = operation.ZoneId,
                DroneId = success ? operation.DroneId : null,
                Reason = operation.Status == DroneAssignmentStatus.Released
                    ? "Assignment was already released."
                    : operation.Reason
            };
        }

        private static async Task<List<T>> ReadAllValuesAsync<T>(IReliableDictionary<Guid, T> dictionary, ITransaction tx)
        {
            var values = new List<T>();

            var enumerable = await dictionary.CreateEnumerableAsync(tx);

            using (var enumerator = enumerable.GetAsyncEnumerator())
            {
                while (await enumerator.MoveNextAsync(CancellationToken.None))
                {
                    values.Add(enumerator.Current.Value);
                }
            }

            return values;
        }

        private async Task<IReliableDictionary<Guid, Drone>> GetDronesDictionaryAsync()
        {
            return await StateManager.GetOrAddAsync<IReliableDictionary<Guid, Drone>>(DronesDictionaryName);
        }

        private async Task<IReliableDictionary<Guid, DroneAssignmentOperation>> GetAssignmentOperationsDictionaryAsync()
        {
            return await StateManager.GetOrAddAsync<IReliableDictionary<Guid, DroneAssignmentOperation>>(AssignmentOperationsDictionaryName);
        }

        private async Task<IReliableDictionary<Guid, FlightState>> GetFlightsDictionaryAsync()
        {
            return await StateManager.GetOrAddAsync<IReliableDictionary<Guid, FlightState>>(FlightsDictionaryName);
        }

        public async Task<OperationResult> ScheduleFlightAsync(FlightRequest request)
        {
            var validationResult = ValidateFlightRequest(request);

            if (validationResult != null)
                return Failure(validationResult);

            var assignmentOperationsDict = await GetAssignmentOperationsDictionaryAsync();
            var dronesDict = await GetDronesDictionaryAsync();
            var flightsDict = await GetFlightsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var assignmentResult = await assignmentOperationsDict.TryGetValueAsync(tx, request.TxId, LockMode.Update);
                var droneResult = await dronesDict.TryGetValueAsync(tx, request.DroneId, LockMode.Update);
                var existingFlightResult = await flightsDict.TryGetValueAsync(tx, request.OrderId, LockMode.Update);

                // Proveravamo da li je let vec zakazan.
                if (existingFlightResult.HasValue)
                {
                    var existingFlight = existingFlightResult.Value;

                    if (!IsSameFlightRequest(existingFlight.Request, request))
                        throw new InvalidOperationException("Flight request conflict.");

                    if (existingFlight.Status == FlightStatus.CancelledBeforeTakeoff)
                        return Failure(existingFlight.Reason);

                    return Success("Flight already scheduled.");
                }

                if (!assignmentResult.HasValue)
                    return Failure("Assignment does not exist.");

                var assignment = assignmentResult.Value;

                if (assignment.Status != DroneAssignmentStatus.Assigned ||
                    assignment.OrderId != request.OrderId ||
                    assignment.DroneId != request.DroneId ||
                    assignment.ZoneId != request.ZoneId)
                {
                    return Failure("Invalid drone assignment.");
                }

                if (!droneResult.HasValue)
                    return Failure("Drone does not exist.");

                var drone = droneResult.Value;

                if (drone.Status != DroneStatus.Assigned ||
                    drone.AssignedOrderId != request.OrderId ||
                    drone.AssignmentTxId != request.TxId ||
                    drone.ZoneId != request.ZoneId)
                {
                    return Failure("Invalid drone state.");
                }

                int routeLength = request.Reservations.Count;

                bool missedDeparture = GetCurrentSlot() >= request.DepartureSlot;

                var flight = new FlightState
                {
                    Request = request.Copy(),

                    Status = missedDeparture
                        ? FlightStatus.CancelledBeforeTakeoff
                        : FlightStatus.Scheduled,

                    DeliverySlot = request.DepartureSlot + routeLength - 1,

                    AvailableFromSlot = request.DepartureSlot + 2 * routeLength,

                    NextSegmentIndex = 0,
                    ReleasedSegmentCount = 0,

                    TookOffAtUtc = null,
                    DeliveredAtUtc = null,
                    ReturnedAtUtc = null,

                    Reason = missedDeparture
                        ? "Departure slot missed."
                        : string.Empty
                };

                await flightsDict.AddAsync(tx, request.OrderId, flight);

                await tx.CommitAsync();

                if (missedDeparture)
                    return Failure(flight.Reason);

                return Success("Flight scheduled successfully.");
            }
        }

        private string? ValidateFlightRequest(FlightRequest request)
        {
            if (request == null ||
                request.OrderId == Guid.Empty ||
                request.DroneId == Guid.Empty ||
                request.TxId == Guid.Empty)
            {
                return "Invalid request data.";
            }

            if (!IsValidZone(request.ZoneId))
                return "Invalid zone or partition.";

            if (request.DepartureSlot < 0)
                return "Invalid departure slot.";

            if (request.Reservations == null ||
                request.Reservations.Count < 1 ||
                request.Reservations.Count > 4)
            {
                return "Invalid reservation count.";
            }

            if (request.Reservations.Any(r => r == null))
                return "Invalid reservation.";

            int attempt = request.Reservations[0].Attempt;

            if (attempt < 1 || attempt > 3)
                return "Invalid reservation attempt.";

            for (int i = 0; i < request.Reservations.Count; i++)
            {
                var reservation = request.Reservations[i];

                if (reservation.OrderId != request.OrderId ||
                    reservation.TxId != request.TxId ||
                    reservation.DroneId != request.DroneId ||
                    reservation.Attempt != attempt)
                {
                    return "Reservation ownership conflict.";
                }

                if (reservation.Slot != request.DepartureSlot + i)
                    return "Invalid reservation slot.";

                if (reservation.SectorId < 0 || reservation.SectorId > 99)
                    return "Invalid sector ID.";
            }

            // Odrediste dobijamo iz poslednjeg sektora.
            var destination = CoordinateHelper.GetCoordinate(request.Reservations.Last().SectorId);

            if (!CoordinateHelper.IsValidDestination(destination) ||
                CoordinateHelper.GetZoneId(destination) != request.ZoneId)
            {
                return "Invalid destination.";
            }

            var expectedRoute = RouteHelper.BuildRoute(destination);

            if (expectedRoute.Count != request.Reservations.Count)
                return "Invalid route length.";

            for (int i = 0; i < expectedRoute.Count; i++)
            {
                var expectedSectorId = CoordinateHelper.GetSectorId(expectedRoute[i]);

                if (request.Reservations[i].SectorId != expectedSectorId)
                    return "Invalid route.";
            }

            return null;
        }

        private bool IsSameFlightRequest(FlightRequest first, FlightRequest second)
        {
            if (first.OrderId != second.OrderId ||
                first.TxId != second.TxId ||
                first.DroneId != second.DroneId ||
                first.ZoneId != second.ZoneId ||
                first.DepartureSlot != second.DepartureSlot ||
                first.Reservations.Count != second.Reservations.Count)
            {
                return false;
            }

            for (int i = 0; i < first.Reservations.Count; i++)
            {
                var a = first.Reservations[i];
                var b = second.Reservations[i];

                if (a.OrderId != b.OrderId ||
                    a.TxId != b.TxId ||
                    a.DroneId != b.DroneId ||
                    a.SectorId != b.SectorId ||
                    a.Slot != b.Slot ||
                    a.Attempt != b.Attempt)
                {
                    return false;
                }
            }

            return true;
        }

        private long GetCurrentSlot()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                / _slotDurationSeconds;
        }

        public async Task<FlightState?> GetFlightStateAsync(Guid orderId, Guid txId)
        {
            var flight = await GetFlightAsync(orderId);

            return flight != null && flight.Request.TxId == txId
                ? flight
                : null;

        }

        private async Task<FlightState?> GetFlightAsync(Guid orderId)
        {
            var flights = await GetFlightsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var result = await flights.TryGetValueAsync(tx, orderId);

                return result.HasValue ? (result.Value.Copy()) : null;
            }
        }

        // svi zakazani letovi, u toku, i koji se vracaju
        private async Task<List<Guid>> GetActiveFlightIdsAsync(CancellationToken cancellationToken)
        {
            var flights = await GetFlightsDictionaryAsync();
            var scheduled = new List<Guid>();
            var active = new List<Guid>();

            using (var tx = StateManager.CreateTransaction())
            {
                var enumerable = await flights.CreateEnumerableAsync(tx);

                using (var enumerator = enumerable.GetAsyncEnumerator())
                {
                    while (await enumerator.MoveNextAsync(cancellationToken))
                    {
                        var flight = enumerator.Current.Value;

                        if (flight.Status == FlightStatus.Scheduled)
                            scheduled.Add(enumerator.Current.Key);
                        else if (flight.Status == FlightStatus.Flying ||
                                 flight.Status == FlightStatus.Returning)
                            active.Add(enumerator.Current.Key);
                    }
                }
            }

            // Zakazani letovi imaju prednost zbog pocetka slota.
            scheduled.AddRange(active);
            return scheduled;
        }

        private async Task ProcessFlightAsync(Guid orderId, HashSet<Guid> flightsReadyForTakeoff, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var flight = await GetFlightAsync(orderId);

            if (flight == null)
                return;

            switch (flight.Status)
            {
                case FlightStatus.Scheduled:
                    await ProcessScheduledFlightAsync(flight, flightsReadyForTakeoff, cancellationToken);
                    break;

                case FlightStatus.Flying:
                    flightsReadyForTakeoff.Remove(orderId);
                    await ProcessFlyingFlightAsync(flight, cancellationToken);
                    break;

                case FlightStatus.Returning:
                    flightsReadyForTakeoff.Remove(orderId);
                    await ProcessReturningFlightAsync(flight);
                    break;

                default:
                    flightsReadyForTakeoff.Remove(orderId);
                    break;
            }
        }

        private async Task ProcessScheduledFlightAsync(FlightState flight, HashSet<Guid> flightsReadyForTakeoff, CancellationToken cancellationToken)
        {
            var request = flight.Request;
            long currentSlot = GetCurrentSlot();

            if (currentSlot < request.DepartureSlot)
            {
                flightsReadyForTakeoff.Add(request.OrderId);
                return;
            }

            if (!flightsReadyForTakeoff.Contains(request.OrderId) ||
                currentSlot != request.DepartureSlot ||
                !IsTakeoffWindow(request.DepartureSlot))
            {
                await CancelScheduledFlightAsync(flight, "Departure slot missed.");
                flightsReadyForTakeoff.Remove(request.OrderId);
                return;
            }

            // Poslednja provera kompletne rute neposredno pre pivota.
            var result = await FlightValidationHelper.ValidateReservedRouteAsync(request.Reservations);

            cancellationToken.ThrowIfCancellationRequested();

            if (!result.Success)
            {
                await CancelScheduledFlightAsync(flight, result.Reason);
                flightsReadyForTakeoff.Remove(request.OrderId);
                return;
            }

            if (!IsTakeoffWindow(request.DepartureSlot))
            {
                await CancelScheduledFlightAsync(flight, "Departure slot missed.");
                flightsReadyForTakeoff.Remove(request.OrderId);
                return;
            }

            await CommitTakeoffAsync(flight);
            flightsReadyForTakeoff.Remove(request.OrderId);

            // Ne cekamo sledeci prolaz petlje da obradimo prvi sektor.
            var updated = await GetFlightAsync(request.OrderId);

            if (updated != null && updated.Status == FlightStatus.Flying)
                await ProcessFlyingFlightAsync(updated, cancellationToken);
        }

        private bool IsTakeoffWindow(long departureSlot)
        {
            long slotMilliseconds = _slotDurationSeconds * 1000L;
            long start = checked(departureSlot * slotMilliseconds);
            long elapsed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - start;

            // Mala tolerancija zbog tajmera i poziva izmedju servisa.
            long tolerance = Math.Min(1000L, slotMilliseconds / 2);

            return elapsed >= 0 && elapsed < tolerance;
        }

        private async Task CommitTakeoffAsync(FlightState flight)
        {
            await ChangeFlightAndDroneStatusAsync(flight, FlightStatus.Scheduled, FlightStatus.Flying);
        }


        // Menja let, dron i po potrebi dodelu u jednoj lokalnoj transakciji.
        private async Task ChangeFlightAndDroneStatusAsync(FlightState flight, FlightStatus expectedStatus, FlightStatus nextStatus)
        {
            var request = flight.Request;
            var assignments = await GetAssignmentOperationsDictionaryAsync();
            var drones = await GetDronesDictionaryAsync();
            var flights = await GetFlightsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                // Isti redosled zakljucavanja kao ScheduleFlightAsync i ReleaseDroneAsync.
                var assignmentResult = await assignments.TryGetValueAsync(tx, request.TxId, LockMode.Update);
                var droneResult = await drones.TryGetValueAsync(tx, request.DroneId, LockMode.Update);
                var flightResult = await flights.TryGetValueAsync(tx, request.OrderId, LockMode.Update);

                if (!flightResult.HasValue)
                    throw new InvalidOperationException("Flight not found.");

                var current = flightResult.Value;

                if (!IsSameFlightRequest(current.Request, request))
                    throw new InvalidOperationException("Flight request conflict.");

                if (current.Status != expectedStatus)
                    return;

                if (!assignmentResult.HasValue || !droneResult.HasValue)
                    throw new InvalidOperationException("Drone or assignment missing.");

                var assignment = assignmentResult.Value;
                var drone = droneResult.Value;

                if (assignment.Status != DroneAssignmentStatus.Assigned ||
                    assignment.OrderId != request.OrderId ||
                    assignment.DroneId != request.DroneId ||
                    assignment.ZoneId != request.ZoneId ||
                    drone.AssignmentTxId != request.TxId ||
                    drone.AssignedOrderId != request.OrderId ||
                    drone.ZoneId != request.ZoneId)
                    throw new InvalidOperationException("Flight assignment conflict.");

                var updatedFlight = current.Copy();
                var updatedDrone = drone.Copy();

                switch (nextStatus)
                {
                    case FlightStatus.Flying:
                        if (expectedStatus != FlightStatus.Scheduled ||
                            drone.Status != DroneStatus.Assigned ||
                            current.TookOffAtUtc.HasValue)
                            throw new InvalidOperationException("Invalid takeoff state.");

                        // Ponovna provera pod zakljucavanjem, neposredno pre upisa.
                        if (!IsTakeoffWindow(request.DepartureSlot))
                        {
                            updatedFlight.Status = FlightStatus.CancelledBeforeTakeoff;
                            updatedFlight.Reason = "Departure slot missed.";

                            await flights.SetAsync(tx, request.OrderId, updatedFlight);
                            await tx.CommitAsync();
                            return;
                        }

                        updatedFlight.TookOffAtUtc = DateTime.UtcNow;
                        updatedDrone.Status = DroneStatus.Flying;
                        break;

                    case FlightStatus.Returning:
                        if (expectedStatus != FlightStatus.Flying ||
                            drone.Status != DroneStatus.Flying ||
                            !current.TookOffAtUtc.HasValue ||
                            current.NextSegmentIndex != request.Reservations.Count ||
                            current.ReleasedSegmentCount != request.Reservations.Count ||
                            GetCurrentSlot() <= current.DeliverySlot)
                            throw new InvalidOperationException("Invalid delivery state.");

                        // Simulirano vreme isporuke je kraj poslednjeg slota.
                        updatedFlight.DeliveredAtUtc = GetSlotStartUtc(current.DeliverySlot + 1);
                        updatedDrone.Status = DroneStatus.Returning;
                        break;

                    case FlightStatus.Completed:
                        if (expectedStatus != FlightStatus.Returning ||
                            drone.Status != DroneStatus.Returning ||
                            !current.DeliveredAtUtc.HasValue ||
                            GetCurrentSlot() < current.AvailableFromSlot)
                            throw new InvalidOperationException("Invalid return state.");

                        updatedFlight.ReturnedAtUtc = GetSlotStartUtc(current.AvailableFromSlot);
                        updatedDrone.Status = DroneStatus.Available;
                        updatedDrone.AssignedOrderId = null;
                        updatedDrone.AssignmentTxId = null;

                        var updatedAssignment = assignment.Copy();
                        updatedAssignment.Status = DroneAssignmentStatus.Released;
                        updatedAssignment.Reason = "Drone returned to base.";

                        await assignments.SetAsync(tx, request.TxId, updatedAssignment);
                        break;

                    default:
                        throw new InvalidOperationException("Unsupported flight transition.");
                }

                updatedFlight.Status = nextStatus;

                await drones.SetAsync(tx, request.DroneId, updatedDrone);
                await flights.SetAsync(tx, request.OrderId, updatedFlight);
                await tx.CommitAsync();
            }
        }

        private DateTime GetSlotStartUtc(long slot)
        {
            return DateTimeOffset.FromUnixTimeSeconds(checked(slot * _slotDurationSeconds)).UtcDateTime;
        }

        private async Task CancelScheduledFlightAsync(FlightState flight, string reason)
        {
            var flights = await GetFlightsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var result = await flights.TryGetValueAsync(tx, flight.Request.OrderId, LockMode.Update);

                if (!result.HasValue ||
                    result.Value.Request.TxId != flight.Request.TxId ||
                    result.Value.Status != FlightStatus.Scheduled ||
                    result.Value.TookOffAtUtc.HasValue)
                    return;

                var updated = result.Value.Copy();

                updated.Status = FlightStatus.CancelledBeforeTakeoff;
                updated.Reason = reason;

                await flights.SetAsync(tx, flight.Request.OrderId, updated);
                await tx.CommitAsync();
            }
        }

        private async Task ProcessFlyingFlightAsync(FlightState flight, CancellationToken cancellationToken)
        {
            var reservations = flight.Request.Reservations;

            if (flight.NextSegmentIndex < 0 ||
                flight.NextSegmentIndex > reservations.Count ||
                flight.ReleasedSegmentCount < 0 ||
                flight.ReleasedSegmentCount > flight.NextSegmentIndex)
                throw new InvalidOperationException("Invalid flight progress.");

            // Prvo potvrdjujemo ulazak u sektor, zatim oslobadjamo stare slotove.
            while (flight.NextSegmentIndex < reservations.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var reservation = reservations[flight.NextSegmentIndex];

                if (GetCurrentSlot() < reservation.Slot)
                    break;

                var airspace = ServiceProxyHelper.GetAirspaceServiceProxy(reservation.SectorId);
                var result = await airspace.ConfirmSectorEntryAsync(reservation.Copy());

                // Airspace proverava i postojece potvrde; ponavljanje je bezbedno
                // cak i ako je slot u medjuvremenu istekao.
                if (!result.Success)
                {
                    var recovery = flight.Copy();
                    recovery.Status = FlightStatus.RecoveryRequired;
                    recovery.Reason = result.Reason;

                    await SaveFlightProgressAsync(flight, recovery);
                    return;
                }

                var updated = flight.Copy();
                updated.NextSegmentIndex++;

                await SaveFlightProgressAsync(flight, updated);
                flight = updated;
            }

            flight = await ReleaseExpiredReservationsAsync(flight, cancellationToken);

            if (flight.NextSegmentIndex == reservations.Count &&
                flight.ReleasedSegmentCount == reservations.Count &&
                GetCurrentSlot() > flight.DeliverySlot)
            {
                await MarkDeliveredAsync(flight);
            }
        }

        // Oslobadjanje sektora kroz koje je dron prosao
        private async Task<FlightState> ReleaseExpiredReservationsAsync(FlightState flight, CancellationToken cancellationToken)
        {
            while (flight.ReleasedSegmentCount < flight.NextSegmentIndex)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var reservation = flight.Request.Reservations[flight.ReleasedSegmentCount];

                // Sektor je zauzet sve do kraja njegovog slota.
                if (GetCurrentSlot() <= reservation.Slot)
                    break;

                var airspace = ServiceProxyHelper.GetAirspaceServiceProxy(reservation.SectorId);
                var result = await airspace.ReleaseSlotAsync(reservation.Copy());

                if (!result.Success)
                    throw new InvalidOperationException(result.Reason);

                var updated = flight.Copy();
                updated.ReleasedSegmentCount++;

                await SaveFlightProgressAsync(flight, updated);
                flight = updated;
            }

            return flight;
        }

        private async Task MarkDeliveredAsync(FlightState flight)
        {
            await ChangeFlightAndDroneStatusAsync(flight, FlightStatus.Flying, FlightStatus.Returning);
        }

        private async Task ProcessReturningFlightAsync(FlightState flight)
        {
            if (GetCurrentSlot() < flight.AvailableFromSlot)
                return;

            await ChangeFlightAndDroneStatusAsync(flight, FlightStatus.Returning, FlightStatus.Completed);
        }

        private async Task SaveFlightProgressAsync(FlightState previous, FlightState updated)
        {
            var flights = await GetFlightsDictionaryAsync();
            var orderId = previous.Request.OrderId;

            using (var tx = StateManager.CreateTransaction())
            {
                var result = await flights.TryGetValueAsync(tx, orderId, LockMode.Update);

                if (!result.HasValue ||
                    result.Value.Request.TxId != previous.Request.TxId ||
                    result.Value.Status != previous.Status ||
                    result.Value.NextSegmentIndex != previous.NextSegmentIndex ||
                    result.Value.ReleasedSegmentCount != previous.ReleasedSegmentCount)
                    throw new InvalidOperationException("Flight progress changed; retry.");

                await flights.SetAsync(tx, orderId, updated.Copy());
                await tx.CommitAsync();
            }
        }



    }
}
