using MarinRGB.Core.SystemIntegration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MarinRGB.Service;

public static class Program
{
    public static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddWindowsService(options =>
        {
            options.ServiceName = ServiceControlClient.ServiceName;
        });
        builder.Services.AddHostedService<MarinRGBWorker>();

        using var host = builder.Build();
        await host.RunAsync();
    }
}
