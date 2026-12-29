using DroneDeliveryApp.Common.Help;
using DroneDeliveryApp.Common.Helpers;
using DroneDeliveryApp.Common.Models;
using DroneDeliveryApp.Common.Models.Enums;
using DroneDeliveryApp.Common.Models.Help;
using DroneDeliveryApp.Common.Services;
using Microsoft.ServiceFabric.Data.Collections;
using Microsoft.ServiceFabric.Services.Communication.Runtime;
using Microsoft.ServiceFabric.Services.Remoting.Runtime;
using Microsoft.ServiceFabric.Services.Runtime;
using System;
using System.Collections.Generic;
using System.Fabric;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DroneDeliveryApp.AirspaceService
{
    /// <summary>
    /// An instance of this class is created for each service replica by the Service Fabric runtime.
    /// </summary>
    internal sealed class AirspaceService : StatefulService, IAirspaceService
    {
        private const string SectorsDictionaryName = "Sectors";
        private const string ReservationOperationsDictionaryName = "ReservationOperations"; // TxId : Attempt : SectorId
        private const string SectorPassagesDictionaryName = "SectorPassages"; // SectorId : SlotId

        private readonly int _slotDurationSeconds;

        public AirspaceService(StatefulServiceContext context)
            : base(context)
        {
            var config = context.CodePackageActivationContext
                .GetConfigurationPackageObject("Config");

            _slotDurationSeconds = int.Parse(config.Settings
                .Sections["DeliverySettings"]
                .Parameters["SlotDurationSeconds"].Value);
        }

        protected override IEnumerable<ServiceReplicaListener> CreateServiceReplicaListeners()
        {
            return this.CreateServiceRemotingReplicaListeners();
        }

        private bool IsValidSectorId(int sectorId)
        {
            return sectorId >= 0 && sectorId < 100;
        }

        private bool IsReservableSector(int sectorId)
        {
            return IsValidSectorId(sectorId) &&
                CoordinateHelper.IsValidDestination(CoordinateHelper.GetCoordinate(sectorId));
        }

        private bool IsSectorOnCurrentPartition(int sectorId)
        {
            var partition = this.Partition;
            if (partition == null)
                throw new InvalidOperationException("Partition is not available.");

            if (partition.PartitionInfo is not Int64RangePartitionInformation partitionInfo)
                throw new InvalidOperationException("Partition information is not of type Int64RangePartitionInformation.");

            long partitionKey = PartitionKeyHelper.Fnv1a64(
                sectorId.ToString(CultureInfo.InvariantCulture));

            return partitionKey >= partitionInfo.LowKey &&
                partitionKey <= partitionInfo.HighKey;
        }

        private static string GetReservationOperationKey(string txId, int attempt, int sectorId)
        {
            return $"{txId}:{attempt}:{sectorId}";
        }

        private static string GetReservationOperationKey(SectorReservation reservation)
        {
            return GetReservationOperationKey(
                reservation.TxId.ToString(),
                reservation.Attempt,
                reservation.SectorId);
        }

        private bool IsSameReservation(SectorReservation? first, SectorReservation? second)
        {
            if (first == null || second == null)
                return false;

            return first.TxId == second.TxId &&
                first.OrderId == second.OrderId &&
                first.DroneId == second.DroneId &&
                first.SectorId == second.SectorId &&
                first.Slot == second.Slot &&
                first.Attempt == second.Attempt;
        }

        private ReservationResult ReservationSuccess(SectorReservation reservation, string reason)
        {
            return new ReservationResult
            {
                TxId = reservation.TxId,
                OrderId = reservation.OrderId,
                DroneId = reservation.DroneId,
                Attempt = reservation.Attempt,
                SectorId = reservation.SectorId,
                Slot = reservation.Slot,
                Success = true,
                Reason = reason,
            };
        }

        private ReservationResult ReservationFailure(SectorReservation reservation, string reason)
        {
            return new ReservationResult
            {
                TxId = reservation.TxId,
                OrderId = reservation.OrderId,
                DroneId = reservation.DroneId,
                Attempt = reservation.Attempt,
                SectorId = reservation.SectorId,
                Slot = reservation.Slot,
                Success = false,
                Reason = reason,
            };
        }

        private async Task<IReliableDictionary<int, SectorState>> GetSectorsDictionaryAsync()
        {
            return await StateManager.GetOrAddAsync<IReliableDictionary<int, SectorState>>(SectorsDictionaryName);
        }

        private async Task<IReliableDictionary<string, ReservationOperation>> GetReservationOperationsDictionaryAsync()
        {
            return await StateManager.GetOrAddAsync<IReliableDictionary<string, ReservationOperation>>(ReservationOperationsDictionaryName);
        }

        private async Task<IReliableDictionary<string, SectorPassage>> GetSectorPassagesDictionaryAsync()
        {
            return await StateManager.GetOrAddAsync<IReliableDictionary<string, SectorPassage>>(SectorPassagesDictionaryName);
        }

        public async Task<SectorState> GetSectorAsync(int sectorId)
        {
            if (!IsValidSectorId(sectorId))
                throw new ArgumentOutOfRangeException(nameof(sectorId), "Sector ID must be between 0 and 99.");

            if (!IsSectorOnCurrentPartition(sectorId))
                throw new InvalidOperationException($"Sector ID {sectorId} is not on the current partition.");

            var sectorsDictionary = await GetSectorsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var sectorStateResult = await sectorsDictionary.TryGetValueAsync(tx, sectorId);
                if (!sectorStateResult.HasValue)
                    return new SectorState { SectorId = sectorId };

                return sectorStateResult.Value.Copy();
            }
        }

        public async Task<SectorReservation?> GetReservationAsync(int sectorId, long slot)
        {
            var sectorState = await GetSectorAsync(sectorId);

            if (sectorState.Reservations.TryGetValue(slot, out var reservation))
                return reservation;

            return null;
        }

        public async Task<List<SectorReservation>> GetSectorReservationsAsync(int sectorId)
        {
            var sectorState = await GetSectorAsync(sectorId);

            return sectorState.Reservations.Values.ToList();
        }

        public async Task<List<SectorReservation>> GetAllReservationsAsync()
        {
            var sectorsDictionary = await GetSectorsDictionaryAsync();
            var activeReservations = new List<SectorReservation>();

            using (var tx = StateManager.CreateTransaction())
            {
                var enumerable = await sectorsDictionary.CreateEnumerableAsync(tx);

                using (var enumerator = enumerable.GetAsyncEnumerator())
                {
                    while (await enumerator.MoveNextAsync(CancellationToken.None))
                    {
                        var sectorState = enumerator.Current.Value;

                        foreach (var reservation in sectorState.Reservations.Values)
                        {
                            activeReservations.Add(reservation.Copy());
                        }
                    }
                }
            }

            return activeReservations;
        }

        private string? ValidateReservation(SectorReservation reservation)
        {
            if (reservation == null)
                throw new ArgumentNullException(nameof(reservation));

            if (reservation.Attempt < 1 || reservation.Attempt > 3)
                return "Attempt must be between 1 and 3.";

            if (!IsReservableSector(reservation.SectorId))
                return $"Sector {reservation.SectorId} is not reservable.";

            if (!IsSectorOnCurrentPartition(reservation.SectorId))
                return $"Sector {reservation.SectorId} is not on the current partition.";

            if (reservation.Slot < 0)
                return "Slot must be a non-negative integer.";

            if (reservation.OrderId == Guid.Empty ||
                reservation.DroneId == Guid.Empty ||
                reservation.TxId == Guid.Empty)
            {
                return "Invalid order, drone or transaction ID.";
            }

            return null;
        }

        public async Task<ReservationResult> ReserveSlotAsync(SectorReservation reservation)
        {
            var validationError = ValidateReservation(reservation);

            if (validationError != null)
                return ReservationFailure(reservation, validationError);

            var operationKey = GetReservationOperationKey(reservation);

            var sectorsDictionary = await GetSectorsDictionaryAsync();
            var reservationOperationsDictionary = await GetReservationOperationsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var existingOperation = await reservationOperationsDictionary.TryGetValueAsync(tx, operationKey, LockMode.Update);

                if (existingOperation.HasValue)
                {
                    var operation = existingOperation.Value;

                    if (!IsSameReservation(operation.Reservation, reservation))
                        return ReservationFailure(reservation, "Conflicting reservation operation.");

                    if (operation.Status == ReservationStatus.Reserved)
                        return ReservationSuccess(operation.Reservation, "Slot already reserved.");

                    return ReservationFailure(reservation, operation.Reason);
                }

                var sectorStateResult = await sectorsDictionary.TryGetValueAsync(tx, reservation.SectorId, LockMode.Update);

                var sectorState = sectorStateResult.HasValue
                    ? sectorStateResult.Value.Copy()
                    : new SectorState { SectorId = reservation.SectorId };

                // Dostupnost proveravamo dok je sektor zakljucan
                string? reason = null;

                if (reservation.Slot <= SlotHelper.GetCurrentSlot(_slotDurationSeconds))
                    reason = "Slot must be in the future.";
                else if (sectorState.Reservations.ContainsKey(reservation.Slot))
                    reason = $"Slot {reservation.Slot} is already reserved.";
                else if (sectorState.Closures.Any(c =>
                    c.FromSlot <= reservation.Slot && reservation.Slot <= c.ToSlot))
                    reason = "Sector is closed.";

                if (reason != null)
                {
                    var rejectedOperation = new ReservationOperation
                    {
                        Reservation = reservation.Copy(),
                        Status = ReservationStatus.Rejected,
                        Reason = reason
                    };

                    await reservationOperationsDictionary.AddAsync(
                        tx, operationKey, rejectedOperation);

                    await tx.CommitAsync();

                    return ReservationFailure(reservation, reason);
                }

                sectorState.Reservations.Add(reservation.Slot, reservation.Copy());

                var reservationOperation = new ReservationOperation
                {
                    Reservation = reservation.Copy(),
                    Status = ReservationStatus.Reserved,
                    Reason = "Reservation successful."
                };

                if (sectorStateResult.HasValue)
                    await sectorsDictionary.SetAsync(tx, reservation.SectorId, sectorState);
                else
                    await sectorsDictionary.AddAsync(tx, reservation.SectorId, sectorState);

                await reservationOperationsDictionary.AddAsync(
                    tx, operationKey, reservationOperation);

                await tx.CommitAsync();

                return ReservationSuccess(reservation, reservationOperation.Reason);
            }
        }

        public async Task<OperationResult> ReleaseSlotAsync(SectorReservation reservation)
        {
            var validationError = ValidateReservation(reservation);

            if (validationError != null)
                return new OperationResult { Success = false, Reason = validationError };

            var operationKey = GetReservationOperationKey(reservation);

            var sectorsDictionary = await GetSectorsDictionaryAsync();
            var reservationOperationsDictionary = await GetReservationOperationsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var existingOperation = await reservationOperationsDictionary
                    .TryGetValueAsync(tx, operationKey, LockMode.Update);

                // Release je stigao pre Reserve
                if (!existingOperation.HasValue)
                {
                    var cancelledOperation = new ReservationOperation
                    {
                        Reservation = reservation.Copy(),
                        Status = ReservationStatus.Cancelled,
                        Reason = "Reservation cancelled before execution."
                    };

                    await reservationOperationsDictionary.AddAsync(
                        tx, operationKey, cancelledOperation);

                    await tx.CommitAsync();

                    return new OperationResult
                    {
                        Success = true,
                        Reason = "Reservation cancelled."
                    };
                }

                var operation = existingOperation.Value;

                if (!IsSameReservation(operation.Reservation, reservation))
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Conflicting reservation operation."
                    };
                }

                if (operation.Status == ReservationStatus.Released ||
                    operation.Status == ReservationStatus.Rejected ||
                    operation.Status == ReservationStatus.Cancelled)
                {
                    return new OperationResult
                    {
                        Success = true,
                        Reason = "No active reservation."
                    };
                }

                if (operation.Status != ReservationStatus.Reserved)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Invalid reservation status."
                    };
                }

                var sectorStateResult = await sectorsDictionary
                    .TryGetValueAsync(tx, reservation.SectorId, LockMode.Update);

                if (!sectorStateResult.HasValue)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Sector state not found."
                    };
                }

                var sectorState = sectorStateResult.Value.Copy();

                // Slot je mozda u medjuvremenu dodeljen drugom dronu
                if (!sectorState.Reservations.TryGetValue(reservation.Slot, out var activeReservation) ||
                    !IsSameReservation(activeReservation, reservation))
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Active reservation does not match the request."
                    };
                }

                sectorState.Reservations.Remove(reservation.Slot);

                var updatedOperation = operation.Copy();
                updatedOperation.Status = ReservationStatus.Released;
                updatedOperation.Reason = "Reservation released successfully.";

                await sectorsDictionary.SetAsync(tx, reservation.SectorId, sectorState);
                await reservationOperationsDictionary.SetAsync(tx, operationKey, updatedOperation);

                await tx.CommitAsync();

                return new OperationResult
                {
                    Success = true,
                    Reason = updatedOperation.Reason
                };
            }
        }

        public async Task<ReservationOperation?> GetReservationOperationAsync(
            Guid txId, int attempt, int sectorId)
        {
            if (!IsValidSectorId(sectorId))
                throw new ArgumentOutOfRangeException(nameof(sectorId));

            if (!IsSectorOnCurrentPartition(sectorId))
                throw new InvalidOperationException($"Sector ID {sectorId} is not on the current partition.");

            var operationKey = GetReservationOperationKey(txId.ToString(), attempt, sectorId);
            var operationsDictionary = await GetReservationOperationsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var operationResult = await operationsDictionary.TryGetValueAsync(tx, operationKey);

                return operationResult.HasValue
                    ? operationResult.Value.Copy()
                    : null;
            }
        }

        public async Task<List<ReservationOperation>> GetAllReservationOperationsAsync()
        {
            var operationsList = new List<ReservationOperation>();

            var operationsDictionary = await GetReservationOperationsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var enumerable = await operationsDictionary.CreateEnumerableAsync(tx);
                using (var enumerator = enumerable.GetAsyncEnumerator())
                {
                    while (await enumerator.MoveNextAsync(CancellationToken.None))
                    {
                        operationsList.Add(enumerator.Current.Value.Copy());
                    }
                }
                return operationsList;
            }

        }

        public async Task<bool> CheckConsistencyAsync()
        {
            var sectorsDictionary = await GetSectorsDictionaryAsync();
            var operationsDictionary = await GetReservationOperationsDictionaryAsync();

            var activeReservations = new Dictionary<string, SectorReservation>();

            using (var tx = StateManager.CreateTransaction())
            {
                // Provera sektora i njihovih rezervacija
                var sectors = await sectorsDictionary.CreateEnumerableAsync(tx);

                using (var enumerator = sectors.GetAsyncEnumerator())
                {
                    while (await enumerator.MoveNextAsync(CancellationToken.None))
                    {
                        var sector = enumerator.Current.Value;

                        if (sector == null || sector.Reservations == null ||
                            !IsValidSectorId(sector.SectorId) ||
                            !IsSectorOnCurrentPartition(sector.SectorId) ||
                            sector.SectorId != enumerator.Current.Key)
                        {
                            return false;
                        }

                        foreach (var pair in sector.Reservations)
                        {
                            var reservation = pair.Value;

                            if (reservation == null ||
                                ValidateReservation(reservation) != null ||
                                reservation.SectorId != sector.SectorId ||
                                reservation.Slot != pair.Key)
                            {
                                return false;
                            }

                            var key = GetReservationOperationKey(reservation);

                            if (activeReservations.ContainsKey(key))
                                return false;

                            activeReservations.Add(key, reservation);
                        }
                    }
                }

                // Provera operacija rezervisanja
                var operations = await operationsDictionary.CreateEnumerableAsync(tx);

                using (var enumerator = operations.GetAsyncEnumerator())
                {
                    while (await enumerator.MoveNextAsync(CancellationToken.None))
                    {
                        var key = enumerator.Current.Key;
                        var operation = enumerator.Current.Value;

                        if (operation == null || operation.Reservation == null ||
                            ValidateReservation(operation.Reservation) != null ||
                            key != GetReservationOperationKey(operation.Reservation))
                        {
                            return false;
                        }

                        bool exists = activeReservations.TryGetValue(
                            key, out var reservation);

                        switch (operation.Status)
                        {
                            case ReservationStatus.Reserved:

                                if (!exists ||
                                    !IsSameReservation(reservation, operation.Reservation))
                                {
                                    return false;
                                }

                                activeReservations.Remove(key);
                                break;

                            case ReservationStatus.Released:
                            case ReservationStatus.Rejected:
                            case ReservationStatus.Cancelled:

                                if (exists)
                                    return false;

                                break;

                            default:
                                return false;
                        }
                    }
                }
            }

            // Svaka rezervacija mora imati odgovarajucu operaciju
            return activeReservations.Count == 0;
        }

        public async Task<bool> IsSlotReservedAsync(int sectorId, long slot)
        {
            var sectorState = await GetSectorAsync(sectorId);

            return sectorState.Reservations.ContainsKey(slot);
        }

        public async Task<bool> IsSectorClosedAsync(int sectorId, long slot)
        {
            var sectorState = await GetSectorAsync(sectorId);

            return sectorState.Closures.Any(c => c.FromSlot <= slot && slot <= c.ToSlot);
        }

        public async Task<bool> IsSlotAvailableAsync(int sectorId, long slot)
        {
            if (!IsReservableSector(sectorId) ||
                slot <= SlotHelper.GetCurrentSlot(_slotDurationSeconds))
            {
                return false;
            }

            var sectorState = await GetSectorAsync(sectorId);

            return !sectorState.Reservations.ContainsKey(slot) &&
                !sectorState.Closures.Any(c => c.FromSlot <= slot && slot <= c.ToSlot);
        }


        public async Task<OperationResult> ConfirmSectorEntryAsync(SectorReservation reservation)
        {
            var validationError = ValidateReservation(reservation);

            if (validationError != null)
                return new OperationResult { Success = false, Reason = validationError };

            var sectors = await GetSectorsDictionaryAsync();
            var passages = await GetSectorPassagesDictionaryAsync();

            string key = $"{reservation.SectorId}:{reservation.Slot}";

            using (var tx = StateManager.CreateTransaction())
            {
                // Sektor je zakljucan i tokom provere i tokom potvrde ulaska.
                var sectorResult = await sectors.TryGetValueAsync(tx, reservation.SectorId, LockMode.Update);

                var existing = await passages.TryGetValueAsync(tx, key, LockMode.Update);

                // Ponovljeni poziv posle failover-a moze stici i posle isteka slota.
                if (existing.HasValue)
                {
                    bool same = IsSameReservation(existing.Value.Reservation, reservation);

                    return new OperationResult
                    {
                        Success = same,
                        Reason = same ? "Sector entry already confirmed." : "Conflicting sector entry."
                    };
                }

                if (!sectorResult.HasValue ||
                    !sectorResult.Value.Reservations.TryGetValue(reservation.Slot, out var active) ||
                    !IsSameReservation(active, reservation))
                {
                    return new OperationResult { Success = false, Reason = "Reservation not found." };
                }

                var sector = sectorResult.Value;

                if (sector.Closures.Any(c => c.FromSlot <= reservation.Slot &&
                                             reservation.Slot <= c.ToSlot))
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Storm: sector is closed."
                    };
                }

                var now = DateTime.UtcNow;
                long currentSlot = new DateTimeOffset(now).ToUnixTimeSeconds() /
                                   (long)_slotDurationSeconds;

                if (currentSlot != reservation.Slot)
                {
                    return new OperationResult { Success = false, Reason = "Sector slot missed." };
                }

                await passages.AddAsync(tx, key, new SectorPassage
                {
                    Reservation = reservation.Copy(),
                    EnteredAtUtc = now
                });

                await tx.CommitAsync();

                return new OperationResult { Success = true, Reason = "Sector entry confirmed." };
            }
        }

        // Istorija prolazaka na trenutnoj particiji, korisna za invariant checker.
        public async Task<List<SectorPassage>> GetAllSectorPassagesAsync()
        {
            var passages = await GetSectorPassagesDictionaryAsync();
            var result = new List<SectorPassage>();

            using (var tx = StateManager.CreateTransaction())
            {
                var enumerable = await passages.CreateEnumerableAsync(tx);

                using (var enumerator = enumerable.GetAsyncEnumerator())
                {
                    while (await enumerator.MoveNextAsync(CancellationToken.None))
                    {
                        var current = enumerator.Current.Value;

                        result.Add(new SectorPassage
                        {
                            Reservation = current.Reservation.Copy(),
                            EnteredAtUtc = current.EnteredAtUtc
                        });
                    }
                }
            }

            return result;
        }

    }
}
