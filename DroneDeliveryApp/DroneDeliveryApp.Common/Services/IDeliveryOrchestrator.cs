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
    public interface IDeliveryOrchestrator : IService
    {
        Task<StartOrderResult> StartOrderAsync(Guid orderId, string userId, string idempotencyKey, Coordinate destination);
        Task<OrderSubmission?> GetOrderSubmissionAsync(Guid orderId, string userId);
        Task<OrchestrationState?> GetOrchestrationStateAsync(Guid orderId, string userId);
    }
}
