using DroneDeliveryApp.Common.Models;
using DroneDeliveryApp.Common.Models.Enums;
using System;

namespace DroneDeliveryApp.Common.Help
{
    public static class  CoordinateHelper
    {

        private const int MaxCoordinateX = 9;
        private const int MaxCoordinateY = 9;
        private const int ZoneSize = 5;

        public static bool IsValidCoordinate(Coordinate c)
        {
            return c != null &&
                c.X >= 0 &&
                c.X <= MaxCoordinateX &&
                c.Y >= 0 &&
                c.Y <= MaxCoordinateY;
        }

        public static ZoneId GetZoneId(Coordinate c)
        {
            if (!IsValidCoordinate(c))
            {
                throw new ArgumentOutOfRangeException(nameof(c), "Coordinate must be inside the city.");
            }

            var zoneIndex = (c.Y >= ZoneSize ? 2 : 0) + (c.X >= ZoneSize ? 1 : 0);
            return (ZoneId)(zoneIndex + 1);
        }

        public static Coordinate GetBaseCoordinate(ZoneId zoneId)
        {
            return zoneId switch
            {
                ZoneId.Zone1 => CreateCoordinate(2, 2),
                ZoneId.Zone2 => CreateCoordinate(7, 2),
                ZoneId.Zone3 => CreateCoordinate(2, 7),
                ZoneId.Zone4 => CreateCoordinate(7, 7),
                _ => throw new ArgumentOutOfRangeException(nameof(zoneId))
            };
        }


        public static bool IsBaseCoordinate(Coordinate c)
        {
            return IsValidCoordinate(c) &&
                (c.X == 2 || c.X == 7) &&
                (c.Y == 2 || c.Y == 7);
        }

        public static bool IsValidDestination(Coordinate c)
        {
            return IsValidCoordinate(c) && !IsBaseCoordinate(c);
        }

        public static int GetSectorId(Coordinate c)
        {
            if (!IsValidCoordinate(c))
            {
                throw new ArgumentOutOfRangeException(nameof(c), "Coordinate must be inside the city.");
            }

            return c.Y * 10 + c.X;
        }

        public static Coordinate GetCoordinate(int sectorId)
        {
            if (sectorId < 0 || sectorId > 99)
            {
                throw new ArgumentOutOfRangeException(nameof(sectorId), "Sector ID must be between 0 and 99.");
            }

            return CreateCoordinate(sectorId % 10, sectorId / 10);
        }

        public static int GetManhattanDistance(Coordinate first, Coordinate second)
        {
            if (!IsValidCoordinate(first))
            {
                throw new ArgumentOutOfRangeException(nameof(first), "Coordinate must be inside the city.");
            }

            if (!IsValidCoordinate(second))
            {
                throw new ArgumentOutOfRangeException(nameof(second), "Coordinate must be inside the city.");
            }

            return Math.Abs(first.X - second.X) + Math.Abs(first.Y - second.Y);
        }

        private static Coordinate CreateCoordinate(int x, int y)
        {
            return new Coordinate
            {
                X = x,
                Y = y
            };
        }
    }
}