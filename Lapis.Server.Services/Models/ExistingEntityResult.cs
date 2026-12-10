using Lapis.Server.Data.Models;

namespace Lapis.Server.Services.Models
{
    public class ExistingEntityResult<T> where T : class, IBaseModel
    {
        public T Value { get; set; }
        public bool Existing { get; set; }
    }
}
