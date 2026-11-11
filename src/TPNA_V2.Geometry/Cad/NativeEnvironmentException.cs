namespace TPNA_V2.Geometry;

/// <summary>
/// The CAD native runtime cannot load in this environment - an ENVIRONMENT failure, never a
/// geometry verdict. Callers must let it escape instead of folding it into a
/// "measurement failed" result.
/// </summary>
public sealed class NativeEnvironmentException : Exception
{
    public NativeEnvironmentException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
