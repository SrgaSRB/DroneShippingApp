using DroneDeliveryApp.Common.Entities;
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
    public interface IOrderService : IService
    {
        Task<OperationResult> CreateUserAsync(string userId, int initialBalance);
        Task<UserAccount?> GetUserAccountAsync(string userId);
        Task<List<UserAccount>> GetAllAccountsAsync();


        Task<PaymentResult> CreateOrderAndHoldAsync(Guid txId, Guid orderId, string userId, Coordinate destination);
        Task<PaymentResult> ReleaseHoldAsync(Guid txId, string userId);
        Task<PaymentResult> ChargeAsync(Guid txId, string userId);
        Task<PaymentResult> RefundAsync(Guid txId, string userId);
        Task<PaymentResult> RefundForStormAsync(Guid stormTxId, Guid originalTxId, string userId);

        Task<Order?> GetOrderAsync(string userId, Guid orderId);
        Task<List<Order>> GetAllOrdersAsync();
        Task<List<Order>> GetUserOrdersAsync(string userId);
        Task<OperationResult> SetAssignedDroneAsync(string userId, Guid orderId, Guid droneId);
        Task<OperationResult> UpdateOrderStatusAsync(string userId, Guid orderId, OrderStatus status, string reason = "");

        Task<PaymentOperation?> GetPaymentOperationAsync(Guid txId);
        Task<List<PaymentOperation>> GetAllPaymentOperationsAsync();

        Task<bool> CheckConsistencyAsync();

    }
}
