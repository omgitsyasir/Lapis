using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Lapis.SDK.Exceptions
{
    public class InstallException : Exception
    {
        public InstallException(string message) : base(message) { }
    }
}
