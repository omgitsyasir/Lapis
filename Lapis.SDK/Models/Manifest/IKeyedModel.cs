using System;

namespace Lapis.SDK.Models.Manifest;

public interface IKeyedModel
{
    public Guid Id { get; set; }
}