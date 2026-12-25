using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace WorkflowBoard.Core.Secrets;

/// <summary>
/// Windows DPAPI CurrentUser protector (no extra entropy), compatible with the existing secrets.json blob.
/// Compiles on Linux; callers must only invoke it on Windows.
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    const uint CryptProtectUiForbidden = 0x1;

    public Task<byte[]> ProtectAsync(byte[] plain, CancellationToken ct = default)
    {
#if NETFRAMEWORK
        if (!Compat.IsWindows())
#else
        if (!OperatingSystem.IsWindows())
#endif
            throw new SecretStoreException("本机密钥无法写入");
        return Task.FromResult(Protect(plain));
    }

    public Task<byte[]> UnprotectAsync(byte[] protectedBytes, CancellationToken ct = default)
    {
#if NETFRAMEWORK
        if (!Compat.IsWindows())
#else
        if (!OperatingSystem.IsWindows())
#endif
            throw new SecretStoreException("本机密钥无法读取");
        return Task.FromResult(Unprotect(protectedBytes));
    }

    [SupportedOSPlatform("windows")]
    static byte[] Protect(byte[] plain)
    {
        var inBlob = default(DataBlob);
        var outBlob = default(DataBlob);
        inBlob.CbData = plain.Length;
        inBlob.PbData = Marshal.AllocHGlobal(plain.Length);
        try
        {
            Marshal.Copy(plain, 0, inBlob.PbData, plain.Length);
            if (!CryptProtectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, ref outBlob))
                throw new SecretStoreException("本机密钥无法写入");
            var result = new byte[outBlob.CbData];
            Marshal.Copy(outBlob.PbData, result, 0, outBlob.CbData);
            return result;
        }
        finally
        {
            if (inBlob.PbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.PbData);
            if (outBlob.PbData != IntPtr.Zero) LocalFree(outBlob.PbData);
        }
    }

    [SupportedOSPlatform("windows")]
    static byte[] Unprotect(byte[] protectedBytes)
    {
        var inBlob = default(DataBlob);
        var outBlob = default(DataBlob);
        inBlob.CbData = protectedBytes.Length;
        inBlob.PbData = Marshal.AllocHGlobal(protectedBytes.Length);
        try
        {
            Marshal.Copy(protectedBytes, 0, inBlob.PbData, protectedBytes.Length);
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, ref outBlob))
                throw new SecretStoreException("本机密钥无法读取");
            var result = new byte[outBlob.CbData];
            Marshal.Copy(outBlob.PbData, result, 0, outBlob.CbData);
            return result;
        }
        finally
        {
            if (inBlob.PbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.PbData);
            if (outBlob.PbData != IntPtr.Zero) LocalFree(outBlob.PbData);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DataBlob
    {
        public int CbData;
        public IntPtr PbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(
        ref DataBlob dataIn, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, ref DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(
        ref DataBlob dataIn, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, ref DataBlob dataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr handle);
}

/// <summary>Test / non-Windows helper: identity transform. Never used as a production disk format unless explicitly allowed.</summary>
public sealed class IdentitySecretProtector : ISecretProtector
{
    public Task<byte[]> ProtectAsync(byte[] plain, CancellationToken ct = default) => Task.FromResult(plain.ToArray());
    public Task<byte[]> UnprotectAsync(byte[] protectedBytes, CancellationToken ct = default) => Task.FromResult(protectedBytes.ToArray());
}
