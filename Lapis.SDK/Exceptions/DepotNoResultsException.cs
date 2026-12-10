using System;

namespace Lapis.SDK.Exceptions;

public class DepotNoResultsException : Exception
{
    public DepotNoResultsException(string message) : base(message)
    {
        
    }
}