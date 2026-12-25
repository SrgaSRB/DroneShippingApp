using System;
using System.Collections.Generic;
using System.Fabric;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DroneDeliveryApp.Common.Entities;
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

namespace DroneDeliveryApp.OrderService
{
    /// <summary>
    /// An instance of this class is created for each service replica by the Service Fabric runtime.
    /// </summary>
    internal sealed class OrderService : StatefulService, IOrderService
    {
        private const string AccountsDictionaryName = "Accounts";
        private const string OrdersDictionaryName = "Orders";
        private const string PaymentOperationsDictionaryName = "PaymentOperations";


        public OrderService(StatefulServiceContext context)
            : base(context)
        { }


        protected override IEnumerable<ServiceReplicaListener> CreateServiceReplicaListeners()
        {
            return this.CreateServiceRemotingReplicaListeners();
        }


        public async Task<OperationResult> CreateUserAsync(string userId, int initialBalance)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                throw new ArgumentException("User ID cannot be null or whitespace.", nameof(userId));
            }

            if (initialBalance < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(initialBalance), "Initial balance cannot be negative.");
            }

            UserAccount newUserAccount = new UserAccount
            {
                UserId = userId,
                Balance = initialBalance,
                InitialBalance = initialBalance,
                HeldAmount = 0
            };

            using (var tx = StateManager.CreateTransaction())
            {
                var accountsDictionary = await GetAccountsDictionaryAsync();
                var existingAccount = await accountsDictionary.TryGetValueAsync(tx, userId);
                if (existingAccount.HasValue)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "User already exists."
                    };
                }
                await accountsDictionary.AddAsync(tx, userId, newUserAccount);
                await tx.CommitAsync();
            }

            return new OperationResult
            {
                Success = true,
                Reason = "User created successfully."
            };
        }

        public async Task<List<UserAccount>> GetAllAccountsAsync()
        {
            var accounts = new List<UserAccount>();

            using (var tx = StateManager.CreateTransaction())
            {
                var accountsDictionary = await GetAccountsDictionaryAsync();
                var enumerable = await accountsDictionary.CreateEnumerableAsync(tx);

                using (var enumerator = enumerable.GetAsyncEnumerator())
                {
                    while (await enumerator.MoveNextAsync(CancellationToken.None))
                    {
                        accounts.Add(enumerator.Current.Value);
                    }
                }
            }

            return accounts;
        }

        public async Task<UserAccount?> GetUserAccountAsync(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                throw new ArgumentException("User ID cannot be null or whitespace.", nameof(userId));
            }

            using (var tx = StateManager.CreateTransaction())
            {
                var accountsDictionary = await GetAccountsDictionaryAsync();
                var accountResult = await accountsDictionary.TryGetValueAsync(tx, userId);
                if (accountResult.HasValue)
                {
                    return accountResult.Value;
                }
                else
                {
                    return null;
                }
            }
        }

        public async Task<PaymentResult> CreateOrderAndHoldAsync(Guid txId, Guid orderId, string userId, Coordinate destination)
        {
            if (string.IsNullOrWhiteSpace(userId))
                throw new ArgumentException("Invalid user ID.", nameof(userId));

            if (txId == Guid.Empty)
                throw new ArgumentException("Invalid transaction ID.", nameof(txId));

            if (orderId == Guid.Empty)
                throw new ArgumentException("Invalid order ID.", nameof(orderId));

            if (destination == null ||
                !CoordinateHelper.IsValidDestination(destination))
            {
                return PaymentFailure(txId, "Invalid destination.", orderId);
            }


            // Računanje cene

            var zoneId = CoordinateHelper.GetZoneId(destination);

            var baseCoordinate = CoordinateHelper.GetBaseCoordinate(zoneId);

            var distance = CoordinateHelper.GetManhattanDistance(
                baseCoordinate, destination);

            var orderPrice = PriceHelper.CalculateDeliveryPrice(distance);


            var accountsDictionary = await GetAccountsDictionaryAsync();
            var paymentOperationsDictionary = await GetPaymentOperationsDictionaryAsync();
            var ordersDictionary = await GetOrdersDictionaryAsync();


            using (var tx = StateManager.CreateTransaction())
            {

                var accountResult = await accountsDictionary.TryGetValueAsync(tx, userId, LockMode.Update);

                if (!accountResult.HasValue)
                {
                    return PaymentFailure(txId, "User does not exist.", orderId);
                }

                var paymentResult = await paymentOperationsDictionary.TryGetValueAsync(tx, txId, LockMode.Update);

                if (paymentResult.HasValue)
                {
                    var existingPayment = paymentResult.Value;

                    if (existingPayment.UserId != userId)
                    {
                        return PaymentFailure(txId, "Transaction conflict.", orderId);
                    }

                    if (existingPayment.TransactionStatus == TransactionStatus.Cancelled)
                    {
                        return PaymentFailure(txId, "Transaction was cancelled.", orderId);
                    }

                    if (existingPayment.OrderId != orderId)
                    {
                        return PaymentFailure(txId, "Transaction conflict.", orderId);
                    }

                    var existingOrderResult = await ordersDictionary.TryGetValueAsync(tx, orderId);

                    if (!existingOrderResult.HasValue)
                    {
                        return PaymentFailure(txId, "Order does not exist.", orderId);
                    }

                    var existingOrder = existingOrderResult.Value;

                    if (existingOrder.UserId != userId ||
                        existingOrder.Destination.X != destination.X ||
                        existingOrder.Destination.Y != destination.Y)
                    {
                        return PaymentFailure(txId, "Transaction conflict.", orderId);
                    }

                    if (existingPayment.TransactionStatus == TransactionStatus.Held ||
                        existingPayment.TransactionStatus == TransactionStatus.Charged)
                    {
                        return PaymentSuccess(existingPayment, "Hold already completed.");
                    }

                    return PaymentFailure(txId, existingPayment.Reason ?? "Transaction is no longer active.", orderId);
                }

                var orderResult = await ordersDictionary.TryGetValueAsync(tx, orderId, LockMode.Update);

                if (orderResult.HasValue)
                {
                    return PaymentFailure(txId, "Order already exists.", orderId);
                }

                var userAccount = accountResult.Value.Copy();
                bool hasEnoughMoney = userAccount.AvailableBalance >= orderPrice;

                var newOrder = new Order
                {
                    OrderId = orderId,
                    UserId = userId,

                    Destination = new Coordinate
                    {
                        X = destination.X,
                        Y = destination.Y
                    },

                    Price = orderPrice,
                    HeldAmount = hasEnoughMoney ? orderPrice : 0,

                    ChargedAmount = 0,
                    RefundedAmount = 0,

                    Status = hasEnoughMoney
                        ? OrderStatus.Processing
                        : OrderStatus.Rejected,

                    Reason = hasEnoughMoney
                        ? string.Empty
                        : "Insufficient balance."
                };

                var paymentOperation = new PaymentOperation
                {
                    TxId = txId,
                    OrderId = orderId,
                    UserId = userId,
                    Amount = orderPrice,

                    TransactionStatus = hasEnoughMoney
                        ? TransactionStatus.Held
                        : TransactionStatus.Rejected,

                    Type = PaymentOperationType.Hold,

                    Status = hasEnoughMoney
                        ? OperationStatus.Succeeded
                        : OperationStatus.Failed,

                    Reason = hasEnoughMoney
                        ? string.Empty
                        : "Insufficient balance."
                };


                // Blokiranje novca ako ima dovoljno sredstava

                if (hasEnoughMoney)
                {
                    userAccount.HeldAmount += orderPrice;

                    await accountsDictionary.SetAsync(tx, userId, userAccount);
                }

                await ordersDictionary.AddAsync(tx, orderId, newOrder);
                await paymentOperationsDictionary.AddAsync(tx, txId, paymentOperation);
                await tx.CommitAsync();

                if (!hasEnoughMoney)
                {
                    return PaymentFailure(txId, "Insufficient balance.", orderId);
                }

                return PaymentSuccess(paymentOperation, "Money held successfully.");
            }
        }

        public async Task<PaymentResult> ReleaseHoldAsync(Guid txId, string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                throw new ArgumentException("Invalid user ID.", nameof(userId));

            if (txId == Guid.Empty)
                throw new ArgumentException("Invalid transaction ID.", nameof(txId));

            var accountsDictionary = await GetAccountsDictionaryAsync();
            var paymentOperationsDictionary = await GetPaymentOperationsDictionaryAsync();
            var ordersDictionary = await GetOrdersDictionaryAsync();


            using (var tx = StateManager.CreateTransaction())
            {
                var accountResult = await accountsDictionary.TryGetValueAsync(tx, userId, LockMode.Update);

                if (!accountResult.HasValue)
                {
                    return PaymentFailure(txId, "User does not exist.");
                }

                var paymentResult = await paymentOperationsDictionary.TryGetValueAsync(tx, txId, LockMode.Update);

                // Kompenzacija je stigla pre originalnog Hold-a

                if (!paymentResult.HasValue)
                {
                    var cancelledOperation = new PaymentOperation
                    {
                        TxId = txId,
                        UserId = userId,

                        OrderId = Guid.Empty,
                        Amount = 0,

                        TransactionStatus = TransactionStatus.Cancelled,
                        Type = PaymentOperationType.Hold,
                        Status = OperationStatus.Cancelled,

                        Reason = "Hold cancelled before execution."
                    };

                    await paymentOperationsDictionary.AddAsync(tx, txId, cancelledOperation);
                    await tx.CommitAsync();

                    return PaymentSuccess(cancelledOperation, "Hold cancelled.");
                }


                var paymentOperation = paymentResult.Value.Copy();
                if (paymentOperation.UserId != userId)
                {
                    return PaymentFailure(txId, "Transaction conflict.");
                }

                // Idempotentnost

                if (paymentOperation.TransactionStatus == TransactionStatus.Released ||
                    paymentOperation.TransactionStatus == TransactionStatus.Refunded ||
                    paymentOperation.TransactionStatus == TransactionStatus.Rejected ||
                    paymentOperation.TransactionStatus == TransactionStatus.Cancelled)
                {
                    return PaymentSuccess(paymentOperation, "No outstanding hold.");
                }

                if (paymentOperation.TransactionStatus != TransactionStatus.Held)
                {
                    return PaymentFailure(txId, "Transaction is not in held status.");
                }

                var orderResult = await ordersDictionary.TryGetValueAsync(tx, paymentOperation.OrderId, LockMode.Update);

                if (!orderResult.HasValue)
                {
                    return PaymentFailure(txId, "Order does not exist.");
                }

                var userAccount = accountResult.Value.Copy();
                var order = orderResult.Value.Copy();

                if (order.UserId != userId)
                {
                    return PaymentFailure(txId, "Order ownership conflict.");
                }

                if (paymentOperation.Amount <= 0 ||
                    order.HeldAmount != paymentOperation.Amount ||
                    userAccount.HeldAmount < paymentOperation.Amount)
                {
                    return PaymentFailure(txId, "Invalid held amount.");
                }

                if (order.ChargedAmount != 0)
                {
                    return PaymentFailure(txId, "Order has already been charged.");
                }

                userAccount.HeldAmount -= paymentOperation.Amount;
                order.HeldAmount = 0;

                paymentOperation.TransactionStatus = TransactionStatus.Released;
                paymentOperation.Type = PaymentOperationType.ReleaseHold;
                paymentOperation.Status = OperationStatus.Succeeded;
                paymentOperation.Reason = "Hold released.";

                await accountsDictionary.SetAsync(tx, userId, userAccount);
                await ordersDictionary.SetAsync(tx, order.OrderId, order);
                await paymentOperationsDictionary.SetAsync(tx, txId, paymentOperation);

                await tx.CommitAsync();


                return PaymentSuccess(paymentOperation, "Money released successfully.");
            }
        }

        public async Task<PaymentResult> ChargeAsync(Guid txId, string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                throw new ArgumentException("Invalid user ID.", nameof(userId));

            if (txId == Guid.Empty)
                throw new ArgumentException("Invalid transaction ID.", nameof(txId));

            var accountsDictionary = await GetAccountsDictionaryAsync();
            var paymentOperationsDictionary = await GetPaymentOperationsDictionaryAsync();
            var ordersDictionary = await GetOrdersDictionaryAsync();


            using (var tx = StateManager.CreateTransaction())
            {
                var accountResult = await accountsDictionary.TryGetValueAsync(tx, userId, LockMode.Update);

                if (!accountResult.HasValue)
                {
                    return PaymentFailure(txId, "User does not exist.");
                }

                var paymentResult = await paymentOperationsDictionary.TryGetValueAsync(tx, txId, LockMode.Update);

                if (!paymentResult.HasValue)
                {
                    return PaymentFailure(txId, "Transaction does not exist.");
                }

                var paymentOperation = paymentResult.Value.Copy();

                if (paymentOperation.UserId != userId)
                {
                    return PaymentFailure(txId, "Transaction conflict.");
                }

                // Idempotentnost

                if (paymentOperation.TransactionStatus == TransactionStatus.Charged)
                {
                    return PaymentSuccess(paymentOperation, "Transaction already charged.");
                }

                if (paymentOperation.TransactionStatus != TransactionStatus.Held)
                {
                    return PaymentFailure(txId, "Transaction is not in held status.");
                }

                var orderResult = await ordersDictionary.TryGetValueAsync(tx, paymentOperation.OrderId, LockMode.Update);

                if (!orderResult.HasValue)
                {
                    return PaymentFailure(txId, "Order does not exist.");
                }

                var userAccount = accountResult.Value.Copy();
                var order = orderResult.Value.Copy();

                if (order.UserId != userId)
                {
                    return PaymentFailure(txId, "Order ownership conflict.");
                }

                if (order.Status != OrderStatus.Created &&
                    order.Status != OrderStatus.Processing)
                {
                    return PaymentFailure(txId, "Invalid order status.");
                }

                if (order.ChargedAmount != 0)
                {
                    return PaymentFailure(txId, "Order has already been charged.");
                }

                if (paymentOperation.Amount <= 0 ||
                    order.Price != paymentOperation.Amount ||
                    order.HeldAmount != paymentOperation.Amount ||
                    userAccount.HeldAmount < paymentOperation.Amount)
                {
                    return PaymentFailure(txId, "Invalid held amount.");
                }

                if (userAccount.Balance < paymentOperation.Amount)
                {
                    return PaymentFailure(txId, "Insufficient balance.");
                }

                userAccount.Balance -= paymentOperation.Amount;
                userAccount.HeldAmount -= paymentOperation.Amount;

                order.HeldAmount = 0;
                order.ChargedAmount = paymentOperation.Amount;

                paymentOperation.TransactionStatus = TransactionStatus.Charged;
                paymentOperation.Type = PaymentOperationType.Charge;
                paymentOperation.Status = OperationStatus.Succeeded;
                paymentOperation.Reason = string.Empty;

                await accountsDictionary.SetAsync(tx, userId, userAccount);
                await ordersDictionary.SetAsync(tx, order.OrderId, order);
                await paymentOperationsDictionary.SetAsync(tx, txId, paymentOperation);
                await tx.CommitAsync();

                return PaymentSuccess(paymentOperation, "Order charged successfully.");
            }
        }

        public async Task<PaymentResult> RefundAsync(Guid txId, string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                throw new ArgumentException("Invalid user ID.", nameof(userId));

            if (txId == Guid.Empty)
                throw new ArgumentException("Invalid transaction ID.", nameof(txId));

            var accountsDictionary = await GetAccountsDictionaryAsync();
            var paymentOperationsDictionary = await GetPaymentOperationsDictionaryAsync();
            var ordersDictionary = await GetOrdersDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var accountResult = await accountsDictionary.TryGetValueAsync(tx, userId, LockMode.Update);
                if (!accountResult.HasValue)
                {
                    return PaymentFailure(txId, "User does not exist.");
                }

                var paymentResult = await paymentOperationsDictionary.TryGetValueAsync(tx, txId, LockMode.Update);

                if (!paymentResult.HasValue)
                {
                    return PaymentFailure(txId, "Transaction does not exist.");
                }

                var paymentOperation = paymentResult.Value.Copy();

                if (paymentOperation.UserId != userId)
                {
                    return PaymentFailure(txId, "Transaction conflict.");
                }

                // Idempotentnost

                if (paymentOperation.TransactionStatus == TransactionStatus.Refunded)
                {
                    if (paymentOperation.Type == PaymentOperationType.Refund)
                    {
                        return PaymentSuccess(paymentOperation, "Transaction already refunded.");
                    }

                    return PaymentFailure(txId, "Transaction was refunded by another operation.");
                }

                if (paymentOperation.TransactionStatus != TransactionStatus.Charged ||
                    paymentOperation.Type != PaymentOperationType.Charge)
                {
                    return PaymentFailure(txId, "Transaction is not in charged status.");
                }

                var orderResult = await ordersDictionary.TryGetValueAsync(tx, paymentOperation.OrderId, LockMode.Update);

                if (!orderResult.HasValue)
                {
                    return PaymentFailure(txId, "Order does not exist.");
                }

                var userAccount = accountResult.Value.Copy();
                var order = orderResult.Value.Copy();

                if (order.UserId != userId)
                {
                    return PaymentFailure(txId, "Order ownership conflict.");
                }

                if (order.Status != OrderStatus.Created &&
                    order.Status != OrderStatus.Processing)
                {
                    return PaymentFailure(txId, "Order cannot be refunded before pivot.");
                }

                if (order.RefundedAmount != 0)
                {
                    return PaymentFailure(txId, "Order has already been refunded.");
                }

                if (paymentOperation.Amount <= 0 ||
                    order.Price != paymentOperation.Amount ||
                    order.ChargedAmount != paymentOperation.Amount ||
                    order.HeldAmount != 0)
                {
                    return PaymentFailure(txId, "Invalid charged amount.");
                }

                userAccount.Balance += paymentOperation.Amount;

                order.RefundedAmount = paymentOperation.Amount;

                paymentOperation.TransactionStatus = TransactionStatus.Refunded;
                paymentOperation.Type = PaymentOperationType.Refund;
                paymentOperation.Status = OperationStatus.Succeeded;
                paymentOperation.Reason = "Payment refunded.";

                await accountsDictionary.SetAsync(tx, userId, userAccount);
                await ordersDictionary.SetAsync(tx, order.OrderId, order);
                await paymentOperationsDictionary.SetAsync(tx, txId, paymentOperation);
                await tx.CommitAsync();

                return PaymentSuccess(paymentOperation, "Money refunded successfully.");
            }
        }

        public async Task<PaymentResult> RefundForStormAsync(Guid stormTxId, Guid originalTxId, string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                throw new ArgumentException("Invalid user ID.", nameof(userId));

            if (stormTxId == Guid.Empty)
                throw new ArgumentException("Invalid storm transaction ID.", nameof(stormTxId));

            if (originalTxId == Guid.Empty)
                throw new ArgumentException("Invalid original transaction ID.", nameof(originalTxId));

            if (stormTxId == originalTxId)
            {
                return PaymentFailure(stormTxId, "Storm transaction must have a separate ID.");
            }

            var accountsDictionary = await GetAccountsDictionaryAsync();
            var paymentOperationsDictionary = await GetPaymentOperationsDictionaryAsync();
            var ordersDictionary = await GetOrdersDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var accountResult = await accountsDictionary.TryGetValueAsync(tx, userId, LockMode.Update);

                if (!accountResult.HasValue)
                {
                    return PaymentFailure(stormTxId, "User does not exist.");
                }

                var originalPaymentResult = await paymentOperationsDictionary.TryGetValueAsync(tx, originalTxId, LockMode.Update);

                if (!originalPaymentResult.HasValue)
                {
                    return PaymentFailure(stormTxId, "Original transaction does not exist.");
                }

                var originalPayment = originalPaymentResult.Value.Copy();

                if (originalPayment.UserId != userId)
                {
                    return PaymentFailure(stormTxId, "Transaction conflict.");
                }

                var stormPaymentResult = await paymentOperationsDictionary.TryGetValueAsync(tx, stormTxId, LockMode.Update);

                if (stormPaymentResult.HasValue)
                {
                    var existingStormPayment = stormPaymentResult.Value;

                    if (existingStormPayment.UserId != userId ||
                        existingStormPayment.OrderId != originalPayment.OrderId ||
                        existingStormPayment.RelatedTxId != originalTxId ||
                        existingStormPayment.Type != PaymentOperationType.StormRefund ||
                        existingStormPayment.Amount != originalPayment.Amount)
                    {
                        return PaymentFailure(stormTxId, "Storm transaction conflict.");
                    }

                    if (existingStormPayment.Status == OperationStatus.Succeeded &&
                        existingStormPayment.TransactionStatus == TransactionStatus.Refunded)
                    {
                        return PaymentSuccess(existingStormPayment, "Storm refund already completed.");
                    }

                    return PaymentFailure(stormTxId, "Invalid storm transaction status.");
                }

                if (originalPayment.TransactionStatus == TransactionStatus.Refunded)
                {
                    return PaymentFailure(stormTxId, "Original transaction has already been refunded.");
                }

                if (originalPayment.TransactionStatus != TransactionStatus.Charged ||
                    originalPayment.Type != PaymentOperationType.Charge)
                {
                    return PaymentFailure(stormTxId, "Original transaction is not in charged status.");
                }

                var orderResult = await ordersDictionary.TryGetValueAsync(tx, originalPayment.OrderId, LockMode.Update);

                if (!orderResult.HasValue)
                {
                    return PaymentFailure(stormTxId, "Order does not exist.");
                }

                var userAccount = accountResult.Value.Copy();
                var order = orderResult.Value.Copy();

                if (order.UserId != userId)
                {
                    return PaymentFailure(stormTxId, "Order ownership conflict.");
                }

                if (order.Status != OrderStatus.Flying)
                {
                    return PaymentFailure(stormTxId, "Order is not in flying status.");
                }

                if (order.RefundedAmount != 0)
                {
                    return PaymentFailure(stormTxId, "Order has already been refunded.");
                }

                if (originalPayment.Amount <= 0 ||
                    order.Price != originalPayment.Amount ||
                    order.ChargedAmount != originalPayment.Amount ||
                    order.HeldAmount != 0)
                {
                    return PaymentFailure(stormTxId, "Invalid charged amount.");
                }

                userAccount.Balance += originalPayment.Amount;
                order.RefundedAmount = originalPayment.Amount;

                originalPayment.TransactionStatus = TransactionStatus.Refunded;
                originalPayment.Status = OperationStatus.Succeeded;
                originalPayment.Reason = "Payment refunded due to storm.";


                var stormPaymentOperation = new PaymentOperation
                {
                    TxId = stormTxId,
                    RelatedTxId = originalTxId,

                    OrderId = order.OrderId,
                    UserId = userId,
                    Amount = originalPayment.Amount,

                    TransactionStatus = TransactionStatus.Refunded,
                    Type = PaymentOperationType.StormRefund,
                    Status = OperationStatus.Succeeded,

                    Reason = "Storm refund completed."
                };

                await accountsDictionary.SetAsync(tx, userId, userAccount);
                await ordersDictionary.SetAsync(tx, order.OrderId, order);
                await paymentOperationsDictionary.SetAsync(tx, originalTxId, originalPayment);
                await paymentOperationsDictionary.AddAsync(tx, stormTxId, stormPaymentOperation);
                await tx.CommitAsync();

                return PaymentSuccess(stormPaymentOperation, "Storm refund completed successfully.");
            }
        }

        public async Task<Order?> GetOrderAsync(string userId, Guid orderId)
        {
            var ordersDictionary = await GetOrdersDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var orderResult = await ordersDictionary.TryGetValueAsync(tx, orderId);

                if (!orderResult.HasValue)
                {
                    return null;
                }

                if (orderResult.Value.UserId != userId)
                {
                    return null;
                }

                return orderResult.Value.Copy();
            }
        }

        public async Task<List<Order>> GetAllOrdersAsync()
        {
            var orders = new List<Order>();

            var ordersDictionary = await GetOrdersDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var enumerable = await ordersDictionary.CreateEnumerableAsync(tx);

                using (var enumerator = enumerable.GetAsyncEnumerator())
                {
                    while (await enumerator.MoveNextAsync(CancellationToken.None))
                    {
                        orders.Add(enumerator.Current.Value.Copy());
                    }
                }
            }

            return orders;
        }

        public async Task<List<Order>> GetUserOrdersAsync(string userId)
        {
            var orders = await GetAllOrdersAsync();

            return orders
                .Where(order => order.UserId == userId)
                .ToList();
        }

        public async Task<OperationResult> SetAssignedDroneAsync(string userId, Guid orderId, Guid droneId)
        {
            if (droneId == Guid.Empty)
                throw new ArgumentException("Invalid drone ID.", nameof(droneId));

            var ordersDictionary = await GetOrdersDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var orderResult = await ordersDictionary.TryGetValueAsync(tx, orderId, LockMode.Update);

                if (!orderResult.HasValue)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Order does not exist."
                    };
                }

                var order = orderResult.Value.Copy();

                if (order.UserId != userId)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Order ownership conflict."
                    };
                }

                // Idempotentnost
                if (order.DroneId == droneId)
                {
                    return new OperationResult
                    {
                        Success = true,
                        Reason = "Drone already assigned."
                    };
                }

                if (order.DroneId.HasValue)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Another drone is already assigned."
                    };
                }

                if (order.Status != OrderStatus.Created &&
                    order.Status != OrderStatus.Processing)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Invalid order status."
                    };
                }

                order.DroneId = droneId;

                await ordersDictionary.SetAsync(tx, orderId, order);
                await tx.CommitAsync();

                return new OperationResult
                {
                    Success = true,
                    Reason = "Drone assigned successfully."
                };
            }
        }

        public async Task<OperationResult> UpdateOrderStatusAsync(string userId, Guid orderId, OrderStatus status, string reason = "")
        {
            var ordersDictionary = await GetOrdersDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var orderResult = await ordersDictionary.TryGetValueAsync(tx, orderId, LockMode.Update);

                if (!orderResult.HasValue)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Order does not exist."
                    };
                }

                var order = orderResult.Value.Copy();

                if (order.UserId != userId)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Order ownership conflict."
                    };
                }

                // Idempotentnost
                if (order.Status == status)
                {
                    return new OperationResult
                    {
                        Success = true,
                        Reason = "Order already has this status."
                    };
                }

                if (!IsValidStatusTransition(order.Status, status))
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Invalid status transition."
                    };
                }

                // Narudžba koja poleće mora biti naplaćena
                if (status == OrderStatus.Flying &&
                    (!order.DroneId.HasValue ||
                     order.ChargedAmount != order.Price ||
                     order.HeldAmount != 0 ||
                     order.RefundedAmount != 0))
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Order is not ready for flight."
                    };
                }

                // Isporučena narudžba mora ostati naplaćena
                if (status == OrderStatus.Delivered &&
                    (order.HeldAmount != 0 ||
                     order.ChargedAmount != order.Price ||
                     order.RefundedAmount != 0))
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Invalid payment state."
                    };
                }

                // Odbijene, otkazane i vraćene narudžbe
                // ne smeju imati blokiran ili neto naplaćen novac
                if (status == OrderStatus.Rejected ||
                    status == OrderStatus.Cancelled ||
                    status == OrderStatus.Returned)
                {
                    if (order.HeldAmount != 0 ||
                        order.ChargedAmount != order.RefundedAmount)
                    {
                        return new OperationResult
                        {
                            Success = false,
                            Reason = "Order has outstanding payments."
                        };
                    }

                    if (string.IsNullOrWhiteSpace(reason))
                    {
                        return new OperationResult
                        {
                            Success = false,
                            Reason = "Order status requires a reason."
                        };
                    }
                }

                // Vraćena narudžba je prethodno morala biti naplaćena
                if (status == OrderStatus.Returned &&
                    order.ChargedAmount != order.Price)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Reason = "Invalid returned order payment."
                    };
                }

                order.Status = status;
                order.Reason = reason;

                await ordersDictionary.SetAsync(tx, orderId, order);

                await tx.CommitAsync();

                return new OperationResult
                {
                    Success = true,
                    Reason = "Order status updated successfully."
                };
            }
        }

        public async Task<PaymentOperation?> GetPaymentOperationAsync(Guid txId)
        {
            var paymentOperationsDictionary = await GetPaymentOperationsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var paymentResult = await paymentOperationsDictionary.TryGetValueAsync(tx, txId);

                if (!paymentResult.HasValue)
                {
                    return null;
                }

                return paymentResult.Value.Copy();
            }
        }

        public async Task<List<PaymentOperation>> GetAllPaymentOperationsAsync()
        {
            var payments = new List<PaymentOperation>();

            var paymentOperationsDictionary = await GetPaymentOperationsDictionaryAsync();

            using (var tx = StateManager.CreateTransaction())
            {
                var enumerable = await paymentOperationsDictionary.CreateEnumerableAsync(tx);

                using (var enumerator = enumerable.GetAsyncEnumerator())
                {
                    while (await enumerator.MoveNextAsync(CancellationToken.None))
                    {
                        payments.Add(enumerator.Current.Value.Copy());
                    }
                }
            }

            return payments;
        }

        public async Task<bool> CheckConsistencyAsync()
        {
            var accounts = await GetAllAccountsAsync();
            var orders = await GetAllOrdersAsync();
            var payments = await GetAllPaymentOperationsAsync();

            // Provera računa korisnika

            foreach (var account in accounts)
            {
                if (account.Balance < 0 ||
                    account.HeldAmount < 0 ||
                    account.HeldAmount > account.Balance)
                {
                    return false;
                }

                var userOrders = orders
                    .Where(o => o.UserId == account.UserId)
                    .ToList();

                var totalHeld = userOrders.Sum(o => o.HeldAmount);
                var totalCharged = userOrders.Sum(o => o.ChargedAmount);
                var totalRefunded = userOrders.Sum(o => o.RefundedAmount);

                var expectedBalance =
                    account.InitialBalance - totalCharged + totalRefunded;

                if (account.HeldAmount != totalHeld)
                    return false;

                if (account.Balance != expectedBalance)
                    return false;
            }


            // Provera narudžbi

            foreach (var order in orders)
            {
                if (!accounts.Any(a => a.UserId == order.UserId))
                    return false;

                if (order.Price <= 0 ||
                    order.HeldAmount < 0 ||
                    order.ChargedAmount < 0 ||
                    order.RefundedAmount < 0)
                {
                    return false;
                }

                if (order.HeldAmount + order.ChargedAmount > order.Price ||
                    order.RefundedAmount > order.ChargedAmount)
                {
                    return false;
                }

                // Isporučena narudžba mora biti u potpunosti naplaćena

                if (order.Status == OrderStatus.Delivered)
                {
                    if (order.ChargedAmount != order.Price ||
                        order.HeldAmount != 0 ||
                        order.RefundedAmount != 0)
                    {
                        return false;
                    }
                }

                // Završne neuspešne narudžbe ne smeju imati
                // blokiran ili neto naplaćen novac

                if (order.Status == OrderStatus.Rejected ||
                    order.Status == OrderStatus.Cancelled ||
                    order.Status == OrderStatus.Returned)
                {
                    if (order.HeldAmount != 0 ||
                        order.ChargedAmount != order.RefundedAmount ||
                        string.IsNullOrWhiteSpace(order.Reason))
                    {
                        return false;
                    }
                }


                // 3. Provera finansijskih transakcija narudžbe

                var orderPayments = payments
                    .Where(p => p.OrderId == order.OrderId)
                    .ToList();

                var originalPayments = orderPayments
                    .Where(p => p.Type != PaymentOperationType.StormRefund)
                    .ToList();

                if (originalPayments.Count != 1)
                    return false;

                var originalPayment = originalPayments[0];

                if (originalPayment.Amount != order.Price ||
                    originalPayment.UserId != order.UserId)
                {
                    return false;
                }

                var stormRefunds = orderPayments
                    .Where(p => p.Type == PaymentOperationType.StormRefund)
                    .ToList();

                if (stormRefunds.Count > 1)
                    return false;

                if (stormRefunds.Count == 1)
                {
                    var stormRefund = stormRefunds[0];

                    if (stormRefund.RelatedTxId != originalPayment.TxId ||
                        stormRefund.Amount != order.RefundedAmount ||
                        stormRefund.UserId != order.UserId ||
                        stormRefund.Status != OperationStatus.Succeeded ||
                        stormRefund.TransactionStatus != TransactionStatus.Refunded ||
                        originalPayment.TransactionStatus != TransactionStatus.Refunded)
                    {
                        return false;
                    }
                }

                if (order.Status == OrderStatus.Returned &&
                    (stormRefunds.Count != 1 ||
                     order.ChargedAmount != order.Price ||
                     order.RefundedAmount != order.Price))
                {
                    return false;
                }
            }

            return true;
        }




        private async Task<IReliableDictionary<string, UserAccount>> GetAccountsDictionaryAsync()
        {
            return await StateManager.GetOrAddAsync<IReliableDictionary<string, UserAccount>>(AccountsDictionaryName);
        }

        private async Task<IReliableDictionary<Guid, Order>> GetOrdersDictionaryAsync()
        {
            return await StateManager.GetOrAddAsync<IReliableDictionary<Guid, Order>>(OrdersDictionaryName);
        }

        private async Task<IReliableDictionary<Guid, PaymentOperation>> GetPaymentOperationsDictionaryAsync()
        {
            return await StateManager.GetOrAddAsync<IReliableDictionary<Guid, PaymentOperation>>(PaymentOperationsDictionaryName);
        }


        private static PaymentResult PaymentFailure(Guid txId, string reason, Guid orderId = default)
        {
            return new PaymentResult
            {
                Success = false,
                TxId = txId,
                OrderId = orderId,
                Reason = reason
            };
        }

        private static PaymentResult PaymentSuccess(PaymentOperation operation, string reason = "")
        {
            return new PaymentResult
            {
                Success = true,
                TxId = operation.TxId,
                OrderId = operation.OrderId,
                Amount = operation.Amount,
                Reason = reason
            };
        }


        private bool IsValidStatusTransition(OrderStatus currentStatus, OrderStatus newStatus)
        {
            if (currentStatus == newStatus)
                return true;

            switch (currentStatus)
            {
                case OrderStatus.Created:
                    return newStatus == OrderStatus.Processing ||
                           newStatus == OrderStatus.Rejected ||
                           newStatus == OrderStatus.Cancelled;

                case OrderStatus.Processing:
                    return newStatus == OrderStatus.Flying ||
                           newStatus == OrderStatus.Rejected ||
                           newStatus == OrderStatus.Cancelled;

                case OrderStatus.Flying:
                    return newStatus == OrderStatus.Delivered ||
                           newStatus == OrderStatus.Returned;

                default:
                    return false;
            }
        }

    }
}
