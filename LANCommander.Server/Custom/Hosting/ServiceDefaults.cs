using LANCommander.Server.Custom.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Microsoft.Extensions.Hosting;

// The server's hosting defaults: HTTP client resilience, health checks and OpenTelemetry (OTLP export when
// OTEL_EXPORTER_OTLP_ENDPOINT is set), plus the file logger Startup/Logger.cs uses. Formerly the Aspire
// LANCommander.ServiceDefaults project; Aspire's service discovery went with the AppHost. Kept in this namespace
// so the upstream call sites (Startup/Services.cs AddServiceDefaults, Startup/Logger.cs AddFileLogging) need no edit.
public static class LapisServiceDefaults
{
    private const string HealthEndpointPath = "/health";
    private const string AlivenessEndpointPath = "/alive";

    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.ConfigureOpenTelemetry();

        builder.AddDefaultHealthChecks();

        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            // Turn on resilience by default
            http.AddStandardResilienceHandler();
        });

        return builder;
    }

    public static TBuilder ConfigureOpenTelemetry<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        builder.Logging.AddStandardLogging();

        builder.Services.AddOpenTelemetryDefaults(builder.Environment.ApplicationName, !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]));

        return builder;
    }

    /// <summary>
    /// Registers cross-cutting logging concerns only. Provider registration and minimum levels are
    /// owned by the host application (see LANCommander.Server/Startup/Logger.cs), which drives them
    /// from Settings.yml. Registering providers or calling SetMinimumLevel here would clobber that
    /// configuration, since this runs after the host has already set logging up.
    /// </summary>
    public static void AddStandardLogging(this ILoggingBuilder builder)
    {
        // Add common filters to reduce noise
        builder.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
        builder.AddFilter("Microsoft.AspNetCore.Components", LogLevel.Warning);
        builder.AddFilter("AntDesign", LogLevel.Warning);

        // Add OpenTelemetry logging
        builder.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        });
    }

    public static ILoggingBuilder AddFileLogging(this ILoggingBuilder builder, string logDirectory, LogLevel minimumLevel = LogLevel.Information)
    {
        if (!Directory.Exists(logDirectory))
            Directory.CreateDirectory(logDirectory);

        return builder.AddProvider(new FileLoggerProvider(logDirectory, minimumLevel));
    }

    public static void AddOpenTelemetryDefaults(this IServiceCollection services, string applicationName, bool useOtlpExporter)
    {
        services.AddOpenTelemetry()
            .WithMetrics(metrics =>
            {
                metrics.AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation();
            })
            .WithTracing(tracing =>
            {
                tracing.AddSource(applicationName)
                    .AddAspNetCoreInstrumentation(options =>
                        // Exclude health check requests from tracing
                        options.Filter = context =>
                            !context.Request.Path.StartsWithSegments(HealthEndpointPath)
                            && !context.Request.Path.StartsWithSegments(AlivenessEndpointPath)
                    )
                    // Uncomment the following line to enable gRPC instrumentation (requires the OpenTelemetry.Instrumentation.GrpcNetClient package)
                    //.AddGrpcClientInstrumentation()
                    .AddHttpClientInstrumentation();
            });

        if (useOtlpExporter)
        {
            services.AddOpenTelemetry().UseOtlpExporter();
        }
    }

    public static TBuilder AddDefaultHealthChecks<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddHealthChecks()
            // Add a default liveness check to ensure app is responsive
            .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);

        return builder;
    }
}
