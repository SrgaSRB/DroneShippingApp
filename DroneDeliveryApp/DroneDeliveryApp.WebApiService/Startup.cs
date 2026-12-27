using System;
using System.Fabric;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using DroneDeliveryApp.DroneDeliveryApp.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DroneDeliveryApp.DroneDeliveryApp
{
    public class Startup
    {
        public void ConfigureServices(IServiceCollection services)
        {
            services.AddControllers().AddJsonOptions(options =>
                options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

            services.AddDistributedMemoryCache();
            services.AddSession(options =>
            {
                options.IdleTimeout = TimeSpan.FromHours(2);
                options.Cookie.HttpOnly = true;
                options.Cookie.IsEssential = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            });

            services.AddSingleton<ClientServiceProxies>();
            services.AddScoped<SeedService>();
        }

        public void Configure(WebApplication app)
        {
            app.Use(async (context, next) =>
            {
                try
                {
                    await next();
                }
                catch (Exception ex) when (ex is FabricTransientException || ex is TimeoutException)
                {
                    if (context.Response.HasStarted)
                        throw;

                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(
                        "{\"reason\":\"Service temporarily unavailable; retry with the same Idempotency-Key.\"}");
                }
            });

            app.UseRouting();
            app.UseSession();
            app.UseAuthorization();
            app.MapControllers();
        }
    }
}
