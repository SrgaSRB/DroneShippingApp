using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models.Help
{
    public class OperationResult
    {
        public bool Success { get; set; }
        public string Reason { get; set; } = string.Empty;
    }
}
