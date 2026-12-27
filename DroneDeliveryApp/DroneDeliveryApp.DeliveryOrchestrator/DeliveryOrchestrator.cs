using System;
using System.Collections.Generic;
using System.Fabric;
using System.Threading;
using System.Threading.Tasks;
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

namespace DroneDeliveryApp.DeliveryOrchestrator
{
    internal sealed class DeliveryOrchestrator : StatefulService, IDeliveryOrchestrator
    {
        private const string OrchestrationStatesDictionaryName = "OrchestrationStates";

        public DeliveryOrchestrator(StatefulServiceContext context)
            : base(context)
        {
        }

        protected override IEnumerable<ServiceReplicaListener> CreateServiceReplicaListeners()
        {
            return this.CreateServiceRemotingReplicaListeners();
        }

        protected override Task RunAsync(CancellationToken cancellationToken)
        {
            // Izvršavanje sage posle
            return Task.CompletedTask;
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

        private async Task<IReliableDictionary<Guid, OrchestrationState>>
            GetOrchestrationStatesDictionaryAsync()
        {
            return await StateManager.GetOrAddAsync<IReliableDictionary<Guid, OrchestrationState>>(
                OrchestrationStatesDictionaryName);
        }
    }
}
