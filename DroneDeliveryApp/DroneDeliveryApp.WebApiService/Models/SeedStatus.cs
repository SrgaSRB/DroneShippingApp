namespace DroneDeliveryApp.DroneDeliveryApp.Models
{
    public class SeedStatus
    {
        public int UserCount { get; set; }
        public int DroneCount { get; set; }
        public int OrderCount { get; set; }
        public int AvailableDroneCount { get; set; }
        public bool HasExpectedUsers { get; set; }
        public bool HasExpectedDrones { get; set; }
        public bool HasInitialBalances { get; set; }

        public bool IsSeeded => HasExpectedUsers && HasExpectedDrones;
        public bool IsFresh => IsSeeded && HasInitialBalances
            && OrderCount == 0 && AvailableDroneCount == 12;
    }
}
