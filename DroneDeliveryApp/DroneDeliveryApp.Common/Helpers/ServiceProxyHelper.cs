using DroneDeliveryApp.Common.Help;
using DroneDeliveryApp.Common.Models.Enums;
using DroneDeliveryApp.Common.Services;
using Microsoft.ServiceFabric.Services.Remoting;
using Microsoft.ServiceFabric.Services.Remoting.Client;
using System;

namespace DroneDeliveryApp.Common.Helpers
{
    public static class ServiceProxyHelper
    {

        public static IOrderService GetOrderServiceProxy(string userId)
        {
            return ServiceProxy.Create<IOrderService>(
                ServiceUriHelper.OrderService,
                PartitionKeyHelper.GetUserPartitionKey(userId)
            );
        }

        public static IDroneService GetDroneServiceProxy(ZoneId zoneId)
        {
            return ServiceProxy.Create<IDroneService>(
                ServiceUriHelper.DroneService,
                PartitionKeyHelper.GetDronePartitionKey(zoneId)
            );
        }

        public static IAirspaceService GetAirspaceServiceProxy(int sectorId)
        {
            return ServiceProxy.Create<IAirspaceService>(
                ServiceUriHelper.AirspaceService,
                PartitionKeyHelper.GetSectorPartitionKey(sectorId)
            );
        }


    }
}
