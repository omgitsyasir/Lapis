using System;

namespace Lapis.SDK.Exceptions;

public class InvalidAddressException(string message) : Exception(message)
{
    
}