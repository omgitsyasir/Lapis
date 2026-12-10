using System.Linq;

namespace Lapis.SDK.Extensions
{
    public static class EnumExtensions
    {
        public static bool ValueIsIn<T>(this T value, params T[] values)
        {
            return values.Contains(value);
        }
    }
}
