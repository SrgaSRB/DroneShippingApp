using DroneDeliveryApp.Common.Entities.Enums;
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
using System.Fabric;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DroneDeliveryApp.DroneService
{
    internal sealed class DroneService : StatefulService, IDroneService
    {
        private const string DronesDictionaryName = "Drones";
        private const string AssignmentOperationsDictionaryName = "AssignmentOperations";
        private const int DronesPerZone = 3;

        public DroneService(StatefulServiceContext context)
            : base(context)
        { }

        protected override IEnumerable<ServiceReplicaListener> CreateServiceReplicaListeners()
        {
            return this.CreateServiceRemotingReplicaListeners();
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

        private static DroneAssignmentResult AssignmentFailure(            Guid txId, Guid orderId, ZoneId zoneId, string reason)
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
            return await StateManager.GetOrAddAsync<IReliableDictionary<Guid, DroneAssignmentOperation>>(                AssignmentOperationsDictionaryName);
        }
    }
}
