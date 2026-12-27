using System;
using System.Collections.Generic;
using System.Fabric;
using System.Linq;
using System.Threading.Tasks;
using DroneDeliveryApp.DroneDeliveryApp.Models;
using DroneDeliveryApp.Common.Entities.Enums;
using DroneDeliveryApp.Common.Models.Enums;
using DroneDeliveryApp.Common.Models.Help;

namespace DroneDeliveryApp.DroneDeliveryApp.Services
{
    public class SeedService
    {
        private readonly ClientServiceProxies _proxies;

        public SeedService(ClientServiceProxies proxies)
        {
            _proxies = proxies;
        }

        public async Task<OperationResult> SeedAsync()
        {
            var result = await SeedUsersAsync();
            if (!result.Success)
                return result;

            result = await SeedDronesAsync();
            if (!result.Success)
                return result;

            return Success("Seed completed.");
        }

        public async Task<OperationResult> SeedUsersAsync()
        {
            foreach (var userId in DemoData.UserIds)
            {
                var proxy = _proxies.GetOrderServiceProxy(userId);
                var initialBalance = DemoData.GetInitialBalance(userId);
                var existing = await proxy.GetUserAccountAsync(userId);

                if (existing == null)
                {
                    var result = await proxy.CreateUserAsync(userId, initialBalance);
                    if (!result.Success)
                    {
                        // Korisnik je možda kreiran drugim seed zahtevom.
                        existing = await proxy.GetUserAccountAsync(userId);
                        if (existing == null)
                            return Failure("Could not create " + userId + ": " + result.Reason);
                    }
                }

                if (existing != null && existing.InitialBalance != initialBalance)
                    return Failure("Unexpected initial balance for " + userId + ".");

                // Nikada ne resetuj Balance ili HeldAmount postojećeg korisnika.
            }

            return Success("Users initialized.");
        }

        public async Task<OperationResult> SeedDronesAsync()
        {
            foreach (var zone in DemoData.Zones)
            {
                var proxy = _proxies.GetDroneServiceProxy(zone);
                var drones = await proxy.GetAllDronesAsync();

                // Ne dodaj nove dronove preko već postojećeg ručnog seed-a.
                var expectedIds = Enumerable.Range(1, 3)
                    .Select(number => DemoData.GetSeedDroneId(zone, number))
                    .ToHashSet();

                if (drones.Any(d => d.ZoneId != zone || !expectedIds.Contains(d.Id)))
                    return Failure("Unexpected drone IDs in " + zone + ".");

                foreach (var droneId in expectedIds.OrderBy(id => id))
                {
                    if (drones.Any(d => d.Id == droneId))
                        continue;

                    var result = await proxy.CreateDroneAsync(droneId, zone);
                    if (!result.Success)
                    {
                        var existing = await proxy.GetDroneAsync(droneId);
                        if (existing == null || existing.ZoneId != zone)
                            return Failure("Could not create drone: " + result.Reason);
                    }
                }
            }

            return Success("Drones initialized.");
        }

        public async Task<SeedStatus> CheckSeedAsync()
        {
            var status = new SeedStatus();
            var actualUserIds = new HashSet<string>();
            var initialAmountsValid = true;
            var initialBalancesValid = true;

            // GetAllAccountsAsync i GetAllOrdersAsync vide samo jednu particiju.
            using (var fabricClient = new FabricClient())
            {
                var partitions = await fabricClient.QueryManager
                    .GetPartitionListAsync(_proxies.OrderServiceUri);

                if (partitions.Count == 0)
                    throw new InvalidOperationException("No OrderService partitions found.");

                foreach (var partition in partitions)
                {
                    if (!(partition.PartitionInformation is Int64RangePartitionInformation range))
                        throw new InvalidOperationException("Expected Int64 partitions.");

                    var proxy = _proxies.GetOrderServiceProxy(range.LowKey);
                    var accounts = await proxy.GetAllAccountsAsync();
                    var orders = await proxy.GetAllOrdersAsync();

                    status.UserCount += accounts.Count;
                    status.OrderCount += orders.Count;

                    foreach (var account in accounts)
                    {
                        actualUserIds.Add(account.UserId);
                        var expected = DemoData.GetInitialBalance(account.UserId);
                        if (!DemoData.UserIds.Contains(account.UserId)
                            || account.InitialBalance != expected)
                            initialAmountsValid = false;

                        if (account.Balance != expected || account.HeldAmount != 0)
                            initialBalancesValid = false;
                    }
                }
            }

            status.HasExpectedUsers = status.UserCount == DemoData.UserIds.Count
                && actualUserIds.SetEquals(DemoData.UserIds) && initialAmountsValid;
            status.HasInitialBalances = status.HasExpectedUsers && initialBalancesValid;

            var expectedDronesValid = true;
            foreach (var zone in DemoData.Zones)
            {
                var drones = await _proxies.GetDroneServiceProxy(zone).GetAllDronesAsync();
                status.DroneCount += drones.Count;
                status.AvailableDroneCount += drones.Count(d => d.Status == DroneStatus.Available
                    && d.AssignedOrderId == null && d.AssignmentTxId == null);

                var expectedIds = Enumerable.Range(1, 3)
                    .Select(number => DemoData.GetSeedDroneId(zone, number)).ToHashSet();

                if (drones.Count != 3 || drones.Any(d => d.ZoneId != zone)
                    || !expectedIds.SetEquals(drones.Select(d => d.Id)))
                    expectedDronesValid = false;
            }

            status.HasExpectedDrones = expectedDronesValid && status.DroneCount == 12;
            return status;
        }

        private static OperationResult Success(string reason)
        {
            return new OperationResult { Success = true, Reason = reason };
        }

        private static OperationResult Failure(string reason)
        {
            return new OperationResult { Success = false, Reason = reason };
        }
    }
}
