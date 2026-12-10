using System;

namespace Lapis.SDK.Models
{
    public class GenericGuidsRequest
    {
        public static GenericGuidsRequest Empty => new();

        public Guid[] Guids { get; set; } = [];
    }
}
