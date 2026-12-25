using System;
using System;

namespace DroneDeliveryApp.Common.Helpers
{
    public static class ServiceUriHelper
    {
        private const string ApplicationName = "fabric:/DroneDeliveryApp";

        public static readonly Uri OrderService =
            new Uri($"{ApplicationName}/DroneDeliveryApp.OrderService");

        public static readonly Uri NotificationService =
            new Uri($"{ApplicationName}/DroneDeliveryApp.NotificationService");

        public static readonly Uri DroneService =
            new Uri($"{ApplicationName}/DroneDeliveryApp.DroneService");

        public static readonly Uri AirspaceService =
            new Uri($"{ApplicationName}/DroneDeliveryApp.AirspaceService");

        public static readonly Uri DeliveryOrchestrator =
            new Uri($"{ApplicationName}/DroneDeliveryApp.DeliveryOrchestrator");

        public static readonly Uri AssistantService =
            new Uri($"{ApplicationName}/DroneDeliveryApp.AssistantService");

        public static readonly Uri WebApiService =
            new Uri($"{ApplicationName}/DroneDeliveryApp.DroneDeliveryApp");
    }
}
