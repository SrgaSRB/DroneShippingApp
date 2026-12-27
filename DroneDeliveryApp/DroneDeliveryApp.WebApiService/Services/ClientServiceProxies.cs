using System;
using DroneDeliveryApp.Common.Help;
using DroneDeliveryApp.Common.Models.Enums;
using DroneDeliveryApp.Common.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.ServiceFabric.Services.Client;
using Microsoft.ServiceFabric.Services.Remoting.Client;

namespace DroneDeliveryApp.DroneDeliveryApp.Services
{
    public class ClientServiceProxies
    {
        public Uri OrderServiceUri { get; }
        public Uri DroneServiceUri { get; }
        public Uri OrchestratorUri { get; }

        public ClientServiceProxies(IConfiguration configuration)
        {
            var appUri = (configuration["ServiceUris:Application"]
                ?? "fabric:/DroneDeliveryApp").TrimEnd('/');
            OrderServiceUri = new Uri(configuration["ServiceUris:OrderService"]
                ?? appUri + "/DroneDeliveryApp.OrderService");
            DroneServiceUri = new Uri(configuration["ServiceUris:DroneService"]
                ?? appUri + "/DroneDeliveryApp.DroneService");
            OrchestratorUri = new Uri(configuration["ServiceUris:DeliveryOrchestrator"]
                ?? appUri + "/DroneDeliveryApp.DeliveryOrchestrator");
        }

        public IOrderService GetOrderServiceProxy(string userId)
        {
            return ServiceProxy.Create<IOrderService>(OrderServiceUri,
                PartitionKeyHelper.GetUserPartitionKey(userId));
        }

        public IOrderService GetOrderServiceProxy(long partitionLowKey)
        {
            return ServiceProxy.Create<IOrderService>(OrderServiceUri,
                new ServicePartitionKey(partitionLowKey));
        }

        public IDroneService GetDroneServiceProxy(ZoneId zoneId)
        {
            return ServiceProxy.Create<IDroneService>(DroneServiceUri,
                PartitionKeyHelper.GetDronePartitionKey(zoneId));
        }

        public IDeliveryOrchestrator GetDeliveryOrchestratorProxy(Guid orderId)
        {
            return ServiceProxy.Create<IDeliveryOrchestrator>(OrchestratorUri,
                PartitionKeyHelper.GetOrderPartitionKey(orderId));
        }
    }
}
