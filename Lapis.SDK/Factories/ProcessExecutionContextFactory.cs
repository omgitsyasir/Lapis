using System;
using Lapis.SDK.Abstractions;
using Lapis.SDK.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lapis.SDK.Factories;

public class ProcessExecutionContextFactory(IServiceProvider serviceProvider)
{
    public ProcessExecutionContext Create()
    {
        return new ProcessExecutionContext(
            serviceProvider.GetService<ILogger<ProcessExecutionContext>>())
        {
            GameProcessStarter = serviceProvider.GetService<IGameProcessStarter>(),
        };
    }
}