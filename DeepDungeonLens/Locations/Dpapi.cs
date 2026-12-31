using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DeepDungeonLens.Locations;

/// <summary>
/// Windows DPAPI（目前使用者範圍）。Dalamud 沒有附 System.Security.Cryptography.ProtectedData.dll，所以直接呼叫 crypt32。
/// 格式與 <c>ProtectedData.Protect(data, entropy, CurrentUser)</c> 相同：PalacePal 存的帳號密文可以直接解。
/// 失敗一律擲 <see cref="Win32Exception"/>；呼叫端自己決定退路。
/// </summary>
internal static class Dpapi
{
    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    public static byte[] Protect(byte[] data, byte[]? entropy) => Run(data, entropy, protect: true);

    public static byte[] Unprotect(byte[] data, byte[]? entropy) => Run(data, entropy, protect: false);

    private static byte[] Run(byte[] data, byte[]? entropy, bool protect)
    {
        var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
        var entropyHandle = entropy != null ? GCHandle.Alloc(entropy, GCHandleType.Pinned) : default;
        var output = default(DataBlob);
        try
        {
            var input = new DataBlob { Size = data.Length, Data = dataHandle.AddrOfPinnedObject() };
            var ent = entropy != null
                          ? new DataBlob { Size = entropy.Length, Data = entropyHandle.AddrOfPinnedObject() }
                          : default;
            bool ok = protect
                          ? CryptProtectData(ref input, null, ref ent, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output)
                          : CryptUnprotectData(ref input, IntPtr.Zero, ref ent, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output);
            if (!ok)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            if (output.Data != IntPtr.Zero) LocalFree(output.Data);
            if (entropyHandle.IsAllocated) entropyHandle.Free();
            dataHandle.Free();
        }
    }
}
