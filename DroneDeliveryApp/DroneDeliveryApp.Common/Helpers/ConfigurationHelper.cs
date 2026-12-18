using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DroneDeliveryApp.Common.Helpers
{
    using System.Fabric;

    namespace DroneDeliveryApp.Common.Helpers
    {
        public static class ConfigurationHelper
        {
            public static string GetValue(
                ServiceContext context, string sectionName, string parameterName)
            {
                var configPackage = context.CodePackageActivationContext
                    .GetConfigurationPackageObject("Config");

                return configPackage.Settings
                    .Sections[sectionName]
                    .Parameters[parameterName]
                    .Value;
            }

            public static int GetInt(
                ServiceContext context, string sectionName, string parameterName)
            {
                return int.Parse(GetValue(context, sectionName, parameterName));
            }

            public static bool GetBool(
                ServiceContext context, string sectionName, string parameterName)
            {
                return bool.Parse(GetValue(context, sectionName, parameterName));
            }
        }
    }
}
