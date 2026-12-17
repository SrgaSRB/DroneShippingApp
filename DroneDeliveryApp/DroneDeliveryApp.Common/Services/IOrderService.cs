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
        Task CreateOrderAsync();
        Task RelaseOrderAsync();

        Task ChargeAsync();
        Task RefundAsync();

        Task GetOrderAsync();

    }
}
