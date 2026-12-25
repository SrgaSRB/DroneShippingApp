using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Models
{
    public class UserAccount
    {
        public string UserId { get; set; } = string.Empty;

        public decimal InitialBalance { get; set; }
        public decimal Balance { get; set; }
        public decimal HeldAmount { get; set; } = 0;

        public decimal AvailableBalance => Balance - HeldAmount;


        public UserAccount Copy()
        {
            return (UserAccount)MemberwiseClone();
        }
    }
}
