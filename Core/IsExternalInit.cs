#if NETFRAMEWORK
namespace System.Runtime.CompilerServices
{
    /// <summary>Allows <c>init</c> accessors and records on .NET Framework 4.8.</summary>
    internal static class IsExternalInit
    {
    }
}

namespace System.Runtime.Versioning
{
    [AttributeUsage(AttributeTargets.All, AllowMultiple = true, Inherited = false)]
    internal sealed class SupportedOSPlatformAttribute : Attribute
    {
        public SupportedOSPlatformAttribute(string platformName) => PlatformName = platformName;
        public string PlatformName { get; }
    }
}
#endif
