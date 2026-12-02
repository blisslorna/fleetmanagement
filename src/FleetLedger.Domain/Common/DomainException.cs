using System;

namespace FleetLedger.Domain.Common;

/// <summary>
/// Domain-specific exception thrown when a business invariant is violated.
/// </summary>
public class DomainException : Exception
{
    public DomainException(string message) : base(message) { }
    public DomainException(string message, Exception innerException) : base(message, innerException) { }
}
