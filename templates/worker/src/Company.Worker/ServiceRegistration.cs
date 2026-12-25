using Company.Worker.Health;
using Company.Worker.Processing;
using Microsoft.Extensions.Options;

namespace Company.Worker;

public static class ServiceRegistration
{
    /// <summary>Options (validated at startup), the processing loop, its dependencies and the health checks.</summary>
    public static IServiceCollection AddWorkerProcessing(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<HostOptions>(configuration.GetSection("Host"));
        services.AddOptions<WorkerOptions>()
            .Bind(configuration.GetSection(WorkerOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<WorkerOptions>, WorkerOptionsValidator>();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<Heartbeat>();
        services.AddSingleton<Telemetry>();
        services.AddSingleton<InMemoryWorkSource>();
        services.AddSingleton<IWorkSource>(sp => sp.GetRequiredService<InMemoryWorkSource>()); // replace with your broker
        services.AddScoped<IWorkItemHandler, LoggingWorkItemHandler>(); // replace with your logic
        services.AddHostedService<WorkItemProcessor>();

        services.AddHealthChecks()
            .AddCheck<LivenessCheck>("processing loops", tags: ["live"])
            .AddCheck<ReadinessCheck>("ready", tags: ["ready"]);
        return services;
    }
}
