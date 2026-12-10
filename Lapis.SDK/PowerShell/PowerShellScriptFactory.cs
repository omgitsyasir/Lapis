using System;
using Lapis.SDK.Enums;
using Lapis.SDK.Models;
using Microsoft.Extensions.Options;

namespace Lapis.SDK.PowerShell;

public class PowerShellScriptFactory(IServiceProvider serviceProvider, IOptions<Settings> settings)
{
    public PowerShellScript Create(ScriptType type) => new(serviceProvider, type, settings);
}