using System;

namespace DroneDeliveryApp.Common.Helpers
{
    public static class SlotHelper
    {
        public static long GetSlot(DateTimeOffset utcTime, int slotDurationSeconds)
        {
            if (slotDurationSeconds <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(slotDurationSeconds));
            }

            return utcTime.ToUnixTimeSeconds() / slotDurationSeconds;
        }

        public static long GetCurrentSlot(int slotDuration)
        {
            return GetSlot(DateTimeOffset.UtcNow, slotDuration);
        }

        public static long GetNextSlot(long currentSlot)
        {
            return checked(currentSlot + 1);
        }

        public static long GetNextSlot(int slotDuration)
        {
            return GetNextSlot(GetCurrentSlot(slotDuration));
        }

        public static DateTimeOffset GetSlotStartTime(long slot, TimeSpan slotDuration)
        {
            ValidateSlotDuration(slotDuration);

            var offsetTicks = checked(slot * slotDuration.Ticks);
            return DateTimeOffset.UnixEpoch.AddTicks(offsetTicks);
        }

        public static DateTimeOffset GetSlotEndTime(long slot, TimeSpan slotDuration)
        {
            return GetSlotStartTime(GetNextSlot(slot), slotDuration);
        }

        public static long GetDeliverySlot(long departureSlot, int outboundSegmentCount)
        {
            ValidateSegmentCount(outboundSegmentCount, nameof(outboundSegmentCount));

            return checked(departureSlot + outboundSegmentCount - 1L);
        }

        public static long GetAvailableFromSlot(long deliverySlot, int returnSegmentCount)
        {
            ValidateSegmentCount(returnSegmentCount, nameof(returnSegmentCount));

            var finalReturnSlot = checked(deliverySlot + returnSegmentCount);
            return GetNextSlot(finalReturnSlot);
        }

        private static void ValidateSlotDuration(TimeSpan slotDuration)
        {
            if (slotDuration <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(slotDuration), "Slot duration must be positive.");
            }
        }

        private static void ValidateSegmentCount(int segmentCount, string parameterName)
        {
            if (segmentCount <= 0)
            {
                throw new ArgumentOutOfRangeException(parameterName, "Segment count must be positive.");
            }
        }
    }
}
