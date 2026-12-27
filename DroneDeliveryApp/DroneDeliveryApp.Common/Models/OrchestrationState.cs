using DroneDeliveryApp.Common.DTOs;
using DroneDeliveryApp.Common.Models.Enums;
using DroneDeliveryApp.Common.Models.Help;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    public class OrchestrationState
    {
        public OrderSubmission Request { get; set; } = null!;

        public OrchestrationStep Step { get; set; }

        public DateTime UpdatedAtUtc { get; set; }

        public OrchestrationState Copy()
        {
            var copy = (OrchestrationState)MemberwiseClone();

            copy.Request = Request.Copy();

            return copy;
        }
    }
}
