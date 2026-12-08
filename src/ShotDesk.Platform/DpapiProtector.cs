using System.Security.Cryptography;
using ShotDesk.Core;

namespace ShotDesk.Platform;

/// <summary>Шифрует токены средствами Windows (DPAPI): расшифровать их может только этот пользователь на этом компьютере.</summary>
public sealed class DpapiProtector : ITokenProtector
{
    static readonly byte[] Entropy = System.Text.Encoding.UTF8.GetBytes("ShotDesk.Cloud.v1");
    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
}
