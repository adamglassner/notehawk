using System.Security.Cryptography;
using System.Text;

namespace NoteHawk.Sync;

/// <summary>
/// Shared notebooks, end-to-end encrypted. Each user has an ECDH P-256 key pair: the public key is stored in the clear,
/// the private key sealed with the user's data key. Each shared notebook ("space") has its own random 256-bit key.
/// The owner wraps that key for each member with a key agreed between the owner's private key and the member's public
/// key (ECDH → HKDF-SHA256, info "nh-share-v1:{spaceId}"). The server never sees a space key.
/// </summary>
public static class SyncSharing
{
    public const string PrivateKeyAad = "nh-pk-v1";

    /// <summary>A new key pair: public key (SPKI, base64) and private key (PKCS#8 bytes).</summary>
    public static (string PublicKey, byte[] PrivateKey) NewKeyPair()
    {
        using var ec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return (Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo()), ec.ExportPkcs8PrivateKey());
    }

    public static string SealPrivateKey(byte[] dataKey, byte[] privateKey) => SyncCrypto.Seal(dataKey, privateKey, PrivateKeyAad);
    public static byte[] OpenPrivateKey(byte[] dataKey, string sealedKey) => SyncCrypto.Open(dataKey, sealedKey, PrivateKeyAad);

    /// <summary>True when the text is a P-256 public key.</summary>
    public static bool IsPublicKey(string? text)
    {
        try
        {
            if (string.IsNullOrEmpty(text) || text.Length > 400) return false;
            using var ec = ECDiffieHellman.Create();
            ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(text), out _);
            return ec.KeySize == 256;
        }
        catch { return false; }
    }

    public static byte[] NewSpaceKey() => SyncCrypto.RandomBytes(32);

    private static byte[] Agree(byte[] myPrivateKey, string theirPublicKey, string spaceId)
    {
        using var me = ECDiffieHellman.Create();
        me.ImportPkcs8PrivateKey(myPrivateKey, out _);
        using var them = ECDiffieHellman.Create();
        them.ImportSubjectPublicKeyInfo(Convert.FromBase64String(theirPublicKey), out _);
        byte[] z = me.DeriveRawSecretAgreement(them.PublicKey);
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, z, 32, salt: [], info: Encoding.UTF8.GetBytes("nh-share-v1:" + spaceId));
    }

    private static string MemberAad(string spaceId, string member) => $"nh-space-key-v1:{spaceId}:{member.ToLowerInvariant()}";

    /// <summary>The owner wraps the space key for a member (with the owner's private key and the member's public key).</summary>
    public static string WrapForMember(byte[] spaceKey, string spaceId, byte[] ownerPrivateKey, string memberPublicKey, string memberName) =>
        SyncCrypto.Seal(Agree(ownerPrivateKey, memberPublicKey, spaceId), spaceKey, MemberAad(spaceId, memberName));

    /// <summary>The member opens it (with their private key and the owner's public key).</summary>
    public static byte[] UnwrapFromOwner(string wrapped, string spaceId, byte[] myPrivateKey, string ownerPublicKey, string myName) =>
        SyncCrypto.Open(Agree(myPrivateKey, ownerPublicKey, spaceId), wrapped, MemberAad(spaceId, myName));

    /// <summary>Wrapped with the user's own data key (the owner's copy, and a member's copy once they accept).</summary>
    public static string WrapForSelf(byte[] dataKey, byte[] spaceKey, string spaceId) => SyncCrypto.Seal(dataKey, spaceKey, "nh-space-self-v1:" + spaceId);
    public static byte[] UnwrapSelf(byte[] dataKey, string wrapped, string spaceId) => SyncCrypto.Open(dataKey, wrapped, "nh-space-self-v1:" + spaceId);

    public static string SealName(byte[] spaceKey, string spaceId, string name) => SyncCrypto.Seal(spaceKey, Encoding.UTF8.GetBytes(name), "nh-space-name-v1:" + spaceId);
    public static string OpenName(byte[] spaceKey, string spaceId, string sealedName) => Encoding.UTF8.GetString(SyncCrypto.Open(spaceKey, sealedName, "nh-space-name-v1:" + spaceId));
}
