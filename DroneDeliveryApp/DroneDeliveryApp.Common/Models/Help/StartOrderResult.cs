using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models.Help
{
    public class StartOrderResult : OperationResult
    {
        public Guid OrderId { get; set; }
        public bool AlreadyExists { get; set; }
        public bool IsConflict { get; set; }
    }
}
