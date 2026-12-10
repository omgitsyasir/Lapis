using System;

namespace Lapis.SDK.Models
{
    public abstract class KeyedModel : IKeyedModel
    {
        public Guid Id { get; set; }
    }
}
