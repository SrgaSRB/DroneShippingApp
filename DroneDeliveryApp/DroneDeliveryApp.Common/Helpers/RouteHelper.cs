using DroneDeliveryApp.Common.Help;
using DroneDeliveryApp.Common.Help;
using DroneDeliveryApp.Common.Models;
using DroneDeliveryApp.Common.Models.Enums;
using System;
using System.Collections.Generic;

namespace DroneDeliveryApp.Common.Helpers
{
    public static class RouteHelper
    {               
        private const decimal PricePerStep = 1.30m;

        public static List<Coordinate> BuildRoute(Coordinate destination)
        {
            if (!CoordinateHelper.IsValidDestination(destination))
            {
                throw new ArgumentOutOfRangeException(nameof(destination), "Destination must be inside the city and cannot be a base.");
            }

            var baseCoordinate = CoordinateHelper.GetBaseCoordinate(CoordinateHelper.GetZoneId(destination));
            var path = new List<Coordinate>();
            var currentX = baseCoordinate.X;
            var currentY = baseCoordinate.Y;

            while (currentX != destination.X)
            {
                currentX += Math.Sign(destination.X - currentX);
                path.Add(new Coordinate { X = currentX, Y = currentY });
            }

            while (currentY != destination.Y)
            {
                currentY += Math.Sign(destination.Y - currentY);
                path.Add(new Coordinate { X = currentX, Y = currentY });
            }

            return path;
        }

        public static List<RouteSegment> BuildRouteSegments(List<Coordinate> route, long departureSlot)
        {
            ArgumentNullException.ThrowIfNull(route);

            var segments = new List<RouteSegment>(route.Count);
            for (var i = 0; i < route.Count; i++)
            {
                var coordinate = route[i];
                segments.Add(new RouteSegment
                {
                    Coordinate = new Coordinate { X = coordinate.X, Y = coordinate.Y },
                    SectorId = CoordinateHelper.GetSectorId(coordinate),
                    SequenceNumber = i + 1,
                    Slot = checked(departureSlot + i)
                });
            }

            return segments;
        }

        public static FlightPlan BuildFlightPlan(Coordinate destination, long departureSlot, decimal pricePerStep = PricePerStep)
        {
            if (pricePerStep < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pricePerStep), "Price per step cannot be negative.");
            }

            var zoneId = CoordinateHelper.GetZoneId(destination);
            var baseCoordinate = CoordinateHelper.GetBaseCoordinate(zoneId);
            var route = BuildRoute(destination);
            var segments = BuildRouteSegments(route, departureSlot);
            var deliverySlot = segments[^1].Slot; // ^1 jedan element od kraja

            return new FlightPlan
            {
                ZoneId = zoneId,
                BaseCoordinate = baseCoordinate,
                Destination = new Coordinate { X = destination.X, Y = destination.Y },
                Segments = segments,
                DepartureSlot = departureSlot,
                DeliverySlot = deliverySlot,
                AvailableFromSlot = checked(deliverySlot + route.Count),
                Price = route.Count * pricePerStep
            };
        }
    }
}
