using DroneDeliveryApp.Common.DTOs;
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
using System.Data;
using System.Diagnostics;
using System.Fabric;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace DroneDeliveryApp.DeliveryOrchestrator
{
    internal sealed class DeliveryOrchestrator : StatefulService, IDeliveryOrchestrator
    {
        private readonly int _slotDurationSeconds;
        private const string OrchestrationStatesDictionaryName = "OrchestrationStates";

        public DeliveryOrchestrator(StatefulServiceContext context)
            : base(context)
        {
            var config = context.CodePackageActivationContext
                .GetConfigurationPackageObject("Config");

            _slotDurationSeconds = int.Parse(config.Settings.Sections["DeliverySettings"]
                .Parameters["SlotDurationSeconds"].Value, CultureInfo.InvariantCulture);

            if (_slotDurationSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(_slotDurationSeconds));
        }

        protected override IEnumerable<ServiceReplicaListener> CreateServiceReplicaListeners()
        {
            return this.CreateServiceRemotingReplicaListeners();
        }

        protected override async Task RunAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var orderIds = await GetPendingOrderIdsAsync(cancellationToken);

                    foreach (var orderId in orderIds)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        try
                        {
                            await ProcessOrderAsync(orderId, cancellationToken);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            // Stanje ostaje sacuvano; isti korak ce se ponoviti.
                            Trace.TraceError("Order {0}: {1}", orderId, ex);
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Trace.TraceError("Orchestration loop: {0}", ex);
                }

                await Task.Delay(250, cancellationToken);
            }
        }


        public async Task<OrderSubmission?> GetOrderSubmissionAsync(Guid orderId, string userId)
        {
            if (orderId == Guid.Empty || string.IsNullOrWhiteSpace(userId)
                || userId.Contains("\0") || !IsOrderOnCurrentPartition(orderId))
                return null;

            var dictionary = await GetOrchestrationStatesDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var result = await dictionary.TryGetValueAsync(tx, orderId);

                if (!result.HasValue || result.Value.Request.UserId != userId)
                    return null;

                return result.Value.Request.Copy();
            }
        }

        public async Task<StartOrderResult> StartOrderAsync(Guid orderId, string userId, string idempotencyKey, Coordinate destination)
        {
            var validationError = ValidateStartOrderRequest(orderId, userId, idempotencyKey, destination);

            if (validationError != null)
                return new StartOrderResult
                {
                    OrderId = orderId,
                    Success = false,
                    Reason = validationError
                };

            var dictionary = await GetOrchestrationStatesDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var existingState = await dictionary.TryGetValueAsync(tx, orderId, LockMode.Update);

                if (existingState.HasValue)
                    return GetExistingResult(existingState.Value.Request, userId, idempotencyKey, destination);

                var now = DateTime.UtcNow;
                var newState = new OrchestrationState
                {
                    Request = new OrderSubmission
                    {
                        OrderId = orderId,
                        TxId = Guid.NewGuid(),
                        UserId = userId,
                        IdempotencyKey = idempotencyKey,
                        Destination = new Coordinate { X = destination.X, Y = destination.Y },
                        CreatedAtUtc = now
                    },
                    Step = OrchestrationStep.Accepted,
                    UpdatedAtUtc = now
                };

                // Samo jedan konkurentni zahtev sme da upiše ovaj ključ.
                bool added = await dictionary.TryAddAsync(tx, orderId, newState);

                if (!added)
                {
                    existingState = await dictionary.TryGetValueAsync(tx, orderId);
                    if (!existingState.HasValue)
                        throw new InvalidOperationException("Order state changed; retry request.");

                    return GetExistingResult(existingState.Value.Request, userId, idempotencyKey, destination);
                }

                await tx.CommitAsync();

                return new StartOrderResult
                {
                    OrderId = orderId,
                    Success = true,
                    Reason = "Order accepted."
                };
            }
        }

        private async Task<OrchestrationState?> GetStateAsync(Guid orderId)
        {
            var dictionary = await GetOrchestrationStatesDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var result = await dictionary.TryGetValueAsync(tx, orderId);
                return result.HasValue ? result.Value.Copy() : null;
            }
        }

        public async Task SaveStateAsync(OrchestrationState state)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            var orchestrationStateDictionary = await GetOrchestrationStatesDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var existingState = await orchestrationStateDictionary.TryGetValueAsync(tx, state.Request.OrderId, LockMode.Update);
                if (!existingState.HasValue)
                    throw new InvalidOperationException("Order state does not exist.");

                var newState = state.Copy();
                newState.UpdatedAtUtc = DateTime.UtcNow;

                await orchestrationStateDictionary.SetAsync(tx, state.Request.OrderId, newState);
                await tx.CommitAsync();
            }
        }

        private bool IsTerminalStep(OrchestrationStep step)
        {
            return step == OrchestrationStep.Rejected ||
                   step == OrchestrationStep.Cancelled ||
                   step == OrchestrationStep.Completed;
        }

        public async Task<OrchestrationState?> GetOrchestrationStateAsync(Guid orderId, string userId)
        {
            if (orderId == Guid.Empty || string.IsNullOrWhiteSpace(userId) ||
                userId.Contains("\0") || !IsOrderOnCurrentPartition(orderId))
                return null;

            var state = await GetStateAsync(orderId);

            if (state == null || state.Request.UserId != userId)
                return null;

            return state;
        }

        private async Task PrepareRouteAsync(OrchestrationState state)
        {
            if (!state.DroneId.HasValue || !state.ZoneId.HasValue)
                throw new InvalidOperationException("Drone or zone is not set.");

            var request = state.Request;
            var orderServiceProxy = ServiceProxyHelper.GetOrderServiceProxy(request.UserId);

            var result = await orderServiceProxy.SetAssignedDroneAsync(request.UserId, request.OrderId, state.DroneId.Value);

            if (!result.Success)
            {
                await BeginCompensationAsync(state, OrderStatus.Rejected, result.Reason);
                return;
            }

            state.Attempt = 1;
            state.DepartureSlot = checked(GetCurrentSlot() + 1);
            state.PlannedReservations = BuildPlannedReservations(state);
            state.ConfirmedReservations = new List<SectorReservation>();
            state.Step = OrchestrationStep.ReservingRoute;

            await SaveStateAsync(state);
        }


        private static StartOrderResult GetExistingResult(OrderSubmission request, string userId, string idempotencyKey, Coordinate destination)
        {
            bool sameRequest = request.UserId == userId
                && request.IdempotencyKey == idempotencyKey
                && request.Destination.X == destination.X
                && request.Destination.Y == destination.Y;

            return new StartOrderResult
            {
                OrderId = request.OrderId,
                Success = sameRequest,
                AlreadyExists = true,
                IsConflict = !sameRequest,
                Reason = sameRequest
                    ? "Order already accepted."
                    : "Idempotency-Key was already used for a different request."
            };
        }

        private string? ValidateStartOrderRequest(Guid orderId, string userId,
            string idempotencyKey, Coordinate destination)
        {
            if (orderId == Guid.Empty || string.IsNullOrWhiteSpace(userId)
                || userId.Contains("\0")
                || !IdempotencyKeyHelper.IsValidIdempotencyKey(idempotencyKey))
                return "Invalid request parameters.";

            if (!CoordinateHelper.IsValidDestination(destination))
                return "Invalid destination coordinate.";

            if (IdempotencyKeyHelper.GenerateOrderId(userId, idempotencyKey) != orderId)
                return "Order ID does not match request.";

            if (!IsOrderOnCurrentPartition(orderId))
                return "Order belongs to a different partition.";

            return null;
        }

        private bool IsOrderOnCurrentPartition(Guid orderId)
        {
            if (Partition?.PartitionInfo is not Int64RangePartitionInformation range)
                return false;

            long key = PartitionKeyHelper.Fnv1a64(orderId.ToString("D"));
            return key >= range.LowKey && key <= range.HighKey;
        }

        private async Task<IReliableDictionary<Guid, OrchestrationState>> GetOrchestrationStatesDictionaryAsync()
        {
            return await StateManager.GetOrAddAsync<IReliableDictionary<Guid, OrchestrationState>>(OrchestrationStatesDictionaryName);
        }

        private async Task ExecuteHoldAsync(OrchestrationState state)
        {
            var request = state.Request;
            var orderServiceProxy = ServiceProxyHelper.GetOrderServiceProxy(request.UserId);

            var result = await orderServiceProxy.CreateOrderAndHoldAsync(request.TxId, request.OrderId, request.UserId, request.Destination);

            if (result.Success)
            {
                state.PaymentStatus = TransactionStatus.Held;
                state.Step = OrchestrationStep.OrderHeld;
            }
            else
            {
                state.PaymentStatus = TransactionStatus.Rejected;
                state.Step = OrchestrationStep.Rejected;
                state.FailureStatus = OrderStatus.Rejected;
                state.Reason = string.IsNullOrWhiteSpace(result.Reason)
                    ? "Hold rejected." : result.Reason;
            }

            await SaveStateAsync(state);
        }

        private async Task ExecuteAssignmentAsync(OrchestrationState state)
        {
            var request = state.Request;
            var orderServiceProxy = ServiceProxyHelper.GetOrderServiceProxy(request.UserId);
            var statusResult = await orderServiceProxy.UpdateOrderStatusAsync(request.UserId, request.OrderId, OrderStatus.Processing, string.Empty);

            if (!statusResult.Success)
            {
                await BeginCompensationAsync(state, OrderStatus.Rejected, statusResult.Reason);
                return;
            }

            var zoneId = CoordinateHelper.GetZoneId(request.Destination);
            var droneServiceProxy = ServiceProxyHelper.GetDroneServiceProxy(zoneId);
            var result = await droneServiceProxy.AssignDroneAsync(request.TxId, request.OrderId, zoneId);

            state.ZoneId = zoneId;

            if (!result.Success)
            {
                await BeginCompensationAsync(state, OrderStatus.Rejected, result.Reason);
                return;
            }

            if (!result.DroneId.HasValue || result.DroneId.Value == Guid.Empty)
                throw new InvalidOperationException("Drone service returned an invalid drone ID.");

            state.DroneId = result.DroneId;
            state.Step = OrchestrationStep.DroneAssigned;

            await SaveStateAsync(state);
        }

        private long GetCurrentSlot()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds() / _slotDurationSeconds;
        }

        private async Task<List<Guid>> GetPendingOrderIdsAsync(CancellationToken cancellationToken)
        {
            var dictionary = await GetOrchestrationStatesDictionaryAsync();
            var orderIds = new List<Guid>();

            using (var tx = StateManager.CreateTransaction())
            {
                var enumerable = await dictionary.CreateEnumerableAsync(tx);

                using (var enumerator = enumerable.GetAsyncEnumerator())
                {
                    while (await enumerator.MoveNextAsync(cancellationToken))
                    {
                        if (ShouldProcessOrder(enumerator.Current.Value))
                            orderIds.Add(enumerator.Current.Key);
                    }
                }
            }

            return orderIds;
        }

        private bool ShouldProcessOrder(OrchestrationState state)
        {
            if (IsTerminalStep(state.Step))
                return false;

            return state.Step == OrchestrationStep.Accepted ||
                   state.Step == OrchestrationStep.OrderHeld ||
                   state.Step == OrchestrationStep.DroneAssigned ||
                   state.Step == OrchestrationStep.ReservingRoute ||
                   state.Step == OrchestrationStep.RouteReserved ||
                   state.Step == OrchestrationStep.Charging ||
                   state.Step == OrchestrationStep.ReadyForTakeoff ||
                   state.Step == OrchestrationStep.SchedulingFlight ||
                   state.Step == OrchestrationStep.WaitingForTakeoff ||
                   state.Step == OrchestrationStep.Flying ||
                   state.Step == OrchestrationStep.Returning ||
                   state.Step == OrchestrationStep.Compensating;
        }

        private async Task BeginCompensationAsync(OrchestrationState state, OrderStatus finalStatus, string reason)
        {
            state.Step = OrchestrationStep.Compensating;
            state.FailureStatus = finalStatus;
            state.Reason = string.IsNullOrWhiteSpace(reason) ? "Order could not be processed." : reason;

            await SaveStateAsync(state);
        }

        private List<SectorReservation> BuildPlannedReservations(OrchestrationState state)
        {
            if (!state.DroneId.HasValue || !state.DepartureSlot.HasValue)
                throw new InvalidOperationException("Flight plan is incomplete.");

            var request = state.Request;
            var route = RouteHelper.BuildRoute(request.Destination);
            var segments = RouteHelper.BuildRouteSegments(route, state.DepartureSlot.Value);

            var reservations = new List<SectorReservation>();

            foreach (var segment in segments)
            {
                reservations.Add(new SectorReservation
                {
                    TxId = request.TxId,
                    OrderId = request.OrderId,
                    DroneId = state.DroneId.Value,
                    SectorId = segment.SectorId,
                    Slot = segment.Slot,
                    Attempt = state.Attempt
                });
            }

            return reservations;
        }

        private async Task ProcessOrderAsync(Guid orderId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var state = await GetStateAsync(orderId);

            if (state == null || !ShouldProcessOrder(state))
                return;

            switch (state.Step)
            {
                case OrchestrationStep.Accepted:
                    await ExecuteHoldAsync(state);
                    break;

                case OrchestrationStep.OrderHeld:
                    await ExecuteAssignmentAsync(state);
                    break;

                case OrchestrationStep.DroneAssigned:
                    await PrepareRouteAsync(state);
                    break;

                case OrchestrationStep.ReservingRoute:
                    await ReserveNextSlotAsync(state);
                    break;

                case OrchestrationStep.RouteReserved:
                case OrchestrationStep.Charging:
                    await ExecuteChargeAsync(state);
                    break;

                case OrchestrationStep.ReadyForTakeoff:
                case OrchestrationStep.SchedulingFlight:
                    await ExecuteTakeoffAsync(state);
                    break;

                case OrchestrationStep.WaitingForTakeoff:
                    await WaitForTakeoffAsync(state);
                    break;

                case OrchestrationStep.Flying:
                    await TrackFlightAsync(state);
                    break;

                case OrchestrationStep.Returning:
                    await TrackReturnAsync(state);
                    break;

                case OrchestrationStep.Compensating:
                    await CompensateAsync(state);
                    break;
            }
        }

        private async Task ReserveNextSlotAsync(OrchestrationState state)
        {
            if (!state.DepartureSlot.HasValue)
                throw new InvalidOperationException("Departure slot is not set.");

            if (GetCurrentSlot() >= state.DepartureSlot.Value)
            {
                await BeginCompensationAsync(state, OrderStatus.Cancelled, "Departure slot missed.");
                return;
            }

            var reservation = GetNextReservation(state);

            if (reservation == null)
            {
                if (!IsRouteFullyReserved(state))
                    throw new InvalidOperationException("Invalid reservation plan.");

                state.Step = OrchestrationStep.RouteReserved;
                await SaveStateAsync(state);
                return;
            }

            var airspaceServiceProxy = ServiceProxyHelper.GetAirspaceServiceProxy(reservation.SectorId);
            var result = await airspaceServiceProxy.ReserveSlotAsync(reservation.Copy());

            if (!result.Success)
            {
                await BeginCompensationAsync(state, OrderStatus.Rejected, result.Reason);
                return;
            }

            state.ConfirmedReservations.Add(reservation.Copy());

            if (IsRouteFullyReserved(state))
                state.Step = OrchestrationStep.RouteReserved;

            await SaveStateAsync(state);
        }

        private bool IsRouteFullyReserved(OrchestrationState state)
        {
            return state.PlannedReservations.Count > 0 &&
                   state.ConfirmedReservations.Count == state.PlannedReservations.Count;
        }

        private SectorReservation? GetNextReservation(OrchestrationState state)
        {
            int index = state.ConfirmedReservations.Count;

            if (index >= state.PlannedReservations.Count)
                return null;

            return state.PlannedReservations[index];
        }

        private async Task CompensateAsync(OrchestrationState state)
        {
            if (state.PaymentStatus == TransactionStatus.Charged)
            {
                await RefundOrderAsync(state);
                return;
            }

            if (state.PlannedReservations.Count > 0)
            {
                await ReleaseLastReservationAsync(state);
                return;
            }

            if (state.DroneId.HasValue)
            {
                await ReleaseAssignedDroneAsync(state);
                return;
            }

            if (state.PaymentStatus == TransactionStatus.Held)
            {
                await ReleaseOrderHoldAsync(state);
                return;
            }

            await FinishCompensationAsync(state);
        }

        // Oslobadja samo poslednji rezervaciju
        private async Task ReleaseLastReservationAsync(OrchestrationState state)
        {
            int index = state.PlannedReservations.Count - 1;
            var reservation = state.PlannedReservations[index];

            var airspaceServiceProxy = ServiceProxyHelper.GetAirspaceServiceProxy(reservation.SectorId);
            var result = await airspaceServiceProxy.ReleaseSlotAsync(reservation.Copy());

            EnsureSuccess(result.Success, result.Reason);

            // Oslobadjamo i nepotvrdjene: Reserve je mozda izvrsen bez odgovora.
            // AirspaceService pravi Cancelled zapis ako rezervacija jos ne postoji.
            state.PlannedReservations.RemoveAt(index);
            state.ConfirmedReservations.RemoveAll(r =>
                r.Attempt == reservation.Attempt &&
                r.SectorId == reservation.SectorId &&
                r.Slot == reservation.Slot);

            await SaveStateAsync(state);
        }


        // Oslobadjanje drona
        private async Task ReleaseAssignedDroneAsync(OrchestrationState state)
        {
            if (!state.ZoneId.HasValue)
                throw new InvalidOperationException("Zone is not set.");

            var request = state.Request;
            var droneServiceProxy = ServiceProxyHelper.GetDroneServiceProxy(state.ZoneId.Value);
            var result = await droneServiceProxy.ReleaseDroneAsync(
                request.TxId, request.OrderId, state.ZoneId.Value);

            EnsureSuccess(result.Success, result.Reason);

            state.DroneId = null;
            await SaveStateAsync(state);
        }


        // oslobadjanje BLOKIRANIH sredstava
        private async Task ReleaseOrderHoldAsync(OrchestrationState state)
        {
            var request = state.Request;
            var orderServiceProxy = ServiceProxyHelper.GetOrderServiceProxy(request.UserId);
            var result = await orderServiceProxy.ReleaseHoldAsync(request.TxId, request.UserId);

            EnsureSuccess(result.Success, result.Reason);

            state.PaymentStatus = TransactionStatus.Released;
            await SaveStateAsync(state);
        }

        private async Task FinishCompensationAsync(OrchestrationState state)
        {
            var request = state.Request;
            var finalStatus = state.FailureStatus ?? OrderStatus.Rejected;
            var orderServiceProxy = ServiceProxyHelper.GetOrderServiceProxy(request.UserId);

            var result = await orderServiceProxy.UpdateOrderStatusAsync(request.UserId, request.OrderId, finalStatus, state.Reason);

            EnsureSuccess(result.Success, result.Reason);

            state.Step = finalStatus == OrderStatus.Cancelled
                ? OrchestrationStep.Cancelled
                : OrchestrationStep.Rejected;

            await SaveStateAsync(state);
        }

        private static void EnsureSuccess(bool success, string reason)
        {
            if (!success)
                throw new InvalidOperationException(reason ?? "Operation failed.");
        }

        private async Task ExecuteChargeAsync(OrchestrationState state)
        {
            if (state.Step == OrchestrationStep.RouteReserved)
            {
                if (!IsRouteFullyReserved(state) || !state.DepartureSlot.HasValue)
                {
                    await BeginCompensationAsync(state, OrderStatus.Rejected, "Flight plan is incomplete.");

                    return;
                }

                if (GetCurrentSlot() >= state.DepartureSlot.Value)
                {
                    await BeginCompensationAsync(state, OrderStatus.Cancelled, "Departure slot missed.");

                    return;
                }

                state.Step = OrchestrationStep.Charging;
                await SaveStateAsync(state);
            }

            var orderService = ServiceProxyHelper.GetOrderServiceProxy(state.Request.UserId);

            var result = await orderService.ChargeAsync(state.Request.TxId, state.Request.UserId);

            if (!result.Success)
            {
                await BeginCompensationAsync(state, OrderStatus.Rejected, result.Reason);
                return;
            }

            state.PaymentStatus = TransactionStatus.Charged;
            state.Step = OrchestrationStep.ReadyForTakeoff;

            await SaveStateAsync(state);
        }

        private async Task RefundOrderAsync(OrchestrationState state)
        {
            var orderService = ServiceProxyHelper.GetOrderServiceProxy(state.Request.UserId);
            var result = await orderService.RefundAsync(state.Request.TxId, state.Request.UserId);

            EnsureSuccess(result.Success, result.Reason);

            state.PaymentStatus = TransactionStatus.Refunded;

            await SaveStateAsync(state);
        }

        // pripremanje uslova za poletanje
        private async Task ExecuteTakeoffAsync(OrchestrationState state)
        {
            bool validState =
                state.PaymentStatus == TransactionStatus.Charged &&
                state.DroneId.HasValue &&
                state.DroneId.Value != Guid.Empty &&
                state.ZoneId.HasValue &&
                state.DepartureSlot.HasValue &&
                IsRouteFullyReserved(state);

            if (!validState)
            {
                if (state.Step == OrchestrationStep.SchedulingFlight)
                    throw new InvalidOperationException("Invalid scheduled flight state.");

                await BeginCompensationAsync(state, OrderStatus.Rejected, "Invalid flight plan.");

                return;
            }

            var request = BuildFlightRequest(state);

            // Provere radimo samo pre prvog zakazivanja.
            if (state.Step == OrchestrationStep.ReadyForTakeoff)
            {
                if (GetCurrentSlot() >= request.DepartureSlot)
                {
                    await BeginCompensationAsync(state, OrderStatus.Cancelled, "Departure slot missed.");

                    return;
                }

                var validationResult =
                    await FlightValidationHelper.ValidateReservedRouteAsync(request.Reservations);

                if (!validationResult.Success)
                {
                    await BeginCompensationAsync(state, OrderStatus.Cancelled, validationResult.Reason);

                    return;
                }

                state.Step = OrchestrationStep.SchedulingFlight;

                await SaveStateAsync(state);
            }

            var droneService = ServiceProxyHelper.GetDroneServiceProxy(request.ZoneId);

            var result = await droneService.ScheduleFlightAsync(request);

            if (!result.Success)
            {
                await BeginCompensationAsync(state, OrderStatus.Cancelled, result.Reason);

                return;
            }

            state.Step = OrchestrationStep.WaitingForTakeoff;

            await SaveStateAsync(state);
        }

        private FlightRequest BuildFlightRequest(OrchestrationState state)
        {
            return new FlightRequest
            {
                OrderId = state.Request.OrderId,
                TxId = state.Request.TxId,
                DroneId = state.DroneId!.Value,
                ZoneId = state.ZoneId!.Value,
                DepartureSlot = state.DepartureSlot!.Value,

                Reservations = state.ConfirmedReservations
                    .Select(r => r.Copy())
                    .ToList()
            };
        }

        private async Task WaitForTakeoffAsync(OrchestrationState state)
        {
            var flight = await GetFlightForOrderAsync(state);

            if (flight.Status == FlightStatus.Scheduled)
                return;

            if (flight.Status == FlightStatus.CancelledBeforeTakeoff)
            {
                if (flight.TookOffAtUtc.HasValue)
                    throw new InvalidOperationException("Invalid cancelled flight.");

                await BeginCompensationAsync(state, OrderStatus.Cancelled, flight.Reason);
                return;
            }

            // Nakon failover-a mozemo zateci let koji je vec isporucen ili zavrsen.
            if (!flight.TookOffAtUtc.HasValue)
                throw new InvalidOperationException("Takeoff has not been recorded.");

            if (flight.Status != FlightStatus.Flying &&
                flight.Status != FlightStatus.Returning &&
                flight.Status != FlightStatus.Completed &&
                flight.Status != FlightStatus.RecoveryRequired)
                throw new InvalidOperationException("Unexpected flight status.");

            state.TookOffAtUtc = flight.TookOffAtUtc;
            await SaveStateAsync(state);

            var orderService = ServiceProxyHelper.GetOrderServiceProxy(state.Request.UserId);

            var result = await orderService.UpdateOrderStatusAsync(
                state.Request.UserId, state.Request.OrderId, OrderStatus.Flying, string.Empty);

            EnsureSuccess(result.Success, result.Reason);

            state.Step = OrchestrationStep.Flying;
            await SaveStateAsync(state);
        }

        private async Task<FlightState> GetFlightForOrderAsync(OrchestrationState state)
        {
            if (!state.ZoneId.HasValue || !state.DroneId.HasValue)
                throw new InvalidOperationException("Drone or zone is not set.");

            var droneService = ServiceProxyHelper.GetDroneServiceProxy(state.ZoneId.Value);

            var flight = await droneService.GetFlightStateAsync(
                state.Request.OrderId, state.Request.TxId);

            if (flight == null)
                throw new InvalidOperationException("Flight not found.");

            if (flight.Request.OrderId != state.Request.OrderId ||
                flight.Request.TxId != state.Request.TxId ||
                flight.Request.DroneId != state.DroneId.Value ||
                flight.Request.ZoneId != state.ZoneId.Value ||
                flight.Request.DepartureSlot != state.DepartureSlot)
                throw new InvalidOperationException("Flight does not match orchestration.");

            return flight;
        }

        private async Task TrackFlightAsync(OrchestrationState state)
        {
            var flight = await GetFlightForOrderAsync(state);

            if (!flight.TookOffAtUtc.HasValue)
                throw new InvalidOperationException("Missing takeoff information.");

            if (flight.Status == FlightStatus.RecoveryRequired)
            {
                state.Step = OrchestrationStep.RecoveryRequired;
                state.Reason = flight.Reason;

                await SaveStateAsync(state);
                return;
            }

            if (flight.Status == FlightStatus.Flying)
                return;

            if ((flight.Status != FlightStatus.Returning &&
                 flight.Status != FlightStatus.Completed) ||
                !flight.DeliveredAtUtc.HasValue)
                throw new InvalidOperationException("Invalid delivery state.");

            var orderService = ServiceProxyHelper.GetOrderServiceProxy(state.Request.UserId);

            var result = await orderService.UpdateOrderStatusAsync(
                state.Request.UserId, state.Request.OrderId, OrderStatus.Delivered, string.Empty);

            EnsureSuccess(result.Success, result.Reason);

            state.Step = OrchestrationStep.Returning;
            await SaveStateAsync(state);
        }


        private async Task TrackReturnAsync(OrchestrationState state)
        {
            var flight = await GetFlightForOrderAsync(state);

            if (flight.Status == FlightStatus.Returning)
                return;

            if (flight.Status == FlightStatus.RecoveryRequired)
            {
                state.Step = OrchestrationStep.RecoveryRequired;
                state.Reason = flight.Reason;

                await SaveStateAsync(state);
                return;
            }

            if (flight.Status != FlightStatus.Completed ||
                !flight.DeliveredAtUtc.HasValue ||
                !flight.ReturnedAtUtc.HasValue)
                throw new InvalidOperationException("Invalid return state.");

            // DroneService je vec oslobodio dron i dodelu.
            // Rezervacije ovde ostaju samo kao istorija plana.
            state.Step = OrchestrationStep.Completed;
            await SaveStateAsync(state);
        }


    }
}
