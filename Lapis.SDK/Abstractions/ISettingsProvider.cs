using System;
using System.Threading.Tasks;
using Lapis.SDK.Models;

namespace Lapis.SDK.Abstractions;

public interface ISettingsProvider
{
    Settings CurrentValue { get; }
    void Update(Action<Settings> patch);
}