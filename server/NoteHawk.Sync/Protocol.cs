namespace NoteHawk.Sync;

// Messages of the NoteHawk sync and sharing API (JSON, camelCase). See server/PROTOCOL.md.

public sealed record ServerInfo(string Name, string Version, bool OpenSignup, bool Syncing, int ProtocolVersion);

public sealed record DeviceInfo(string Name, string Platform, string AppVersion);

public sealed record PreloginRequest(string Username);
public sealed record PreloginResponse(string KdfSalt, int Iterations);

public sealed record RegisterRequest(
    string Username,
    string? InviteCode,
    string AuthSecret,
    string KdfSalt,
    int Iterations,
    string WrappedKey,
    string RecoveryAuthSecret,
    string RecoveryWrappedKey,
    DeviceInfo Device);

public sealed record LoginRequest(string Username, string AuthSecret, DeviceInfo Device);

/// <summary>Returned by register, login and recovery: a session token plus what the device needs to open the data key.</summary>
public sealed record SessionResponse(string Token, string Username, string WrappedKey, string KdfSalt, int Iterations, long LatestSeq);

public sealed record RecoveryStartRequest(string Username, string RecoveryAuthSecret);
public sealed record RecoveryStartResponse(string RecoveryWrappedKey);

public sealed record RecoveryFinishRequest(
    string Username,
    string RecoveryAuthSecret,
    string NewAuthSecret,
    string KdfSalt,
    int Iterations,
    string WrappedKey,
    DeviceInfo Device);

public sealed record ChangePasswordRequest(string CurrentAuthSecret, string NewAuthSecret, string KdfSalt, int Iterations, string WrappedKey);

public sealed record AccountResponse(string Username, DateTime CreatedAt, long Records, long FileBytes, List<DeviceSummary> Devices);
public sealed record DeviceSummary(string Id, string Name, string Platform, string AppVersion, DateTime LastSeen, bool IsThisDevice);

/// <summary>One record as stored on the server: identity, server sequence number, last change (UTC ms) and the sealed payload.</summary>
public sealed record Change(string Collection, string Id, long Seq, long Modified, bool Deleted, string? Payload);

public sealed record ChangesResponse(List<Change> Changes, long Latest, bool More);

public sealed record PushChange(string Collection, string Id, long Modified, bool Deleted, string? Payload);
public sealed record PushRequest(List<PushChange> Changes);

/// <summary>"ok" (stored, with its new seq) or "stale" (the server already has a newer version; pull it).</summary>
public sealed record PushResult(string Collection, string Id, string Status, long Seq);
public sealed record PushResponse(List<PushResult> Results, long Latest);

public sealed record ErrorResponse(string Error, string Message);

// ----- Sharing (shared notebooks) -----

/// <summary>A user's sharing key pair: the public key (SPKI, base64) in the clear, the private key sealed with their data key.</summary>
public sealed record UserKeyRequest(string PublicKey, string WrappedPrivateKey);
public sealed record MyKeyResponse(string? PublicKey, string? WrappedPrivateKey);
public sealed record UserKeyResponse(string Username, string PublicKey);

/// <summary>A shared space (one shared notebook). Name and key are sealed; the server can't read either.</summary>
public sealed record CreateSpaceRequest(string Id, string Name, string WrappedKey);
public sealed record RenameSpaceRequest(string Name);
/// <summary>Owner invites someone: the space key wrapped for them (ECDH with their public key).</summary>
public sealed record AddMemberRequest(string Username, string Role, string WrappedKey);
public sealed record SetRoleRequest(string Role);
/// <summary>Accepting an invitation; optionally re-wraps the space key with the member's own data key.</summary>
public sealed record AcceptSpaceRequest(string? WrappedKey);

public sealed record SpaceMember(string Username, string Role, bool Accepted);

/// <summary>A space as one member sees it. WrappedBy is "" when the key is sealed with the member's own data key,
/// otherwise the username whose public key (with the member's private key) opens it.</summary>
public sealed record SpaceInfo(string Id, string Owner, string Role, bool Accepted, string Name, string WrappedKey, string WrappedBy,
    long Latest, DateTime CreatedAt, List<SpaceMember> Members);
public sealed record SpacesResponse(List<SpaceInfo> Spaces);

public static class Roles
{
    public const string Owner = "owner";
    public const string Edit = "edit";
    public const string View = "view";

    public static bool IsValidMemberRole(string? r) => r is Edit or View;
    public static bool CanWrite(string? r) => r is Owner or Edit;
}

public static class Protocol
{
    public const int Version = 1;
    public const int MaxPushBatch = 500;
    public const int MaxPullBatch = 1000;
    public const long MaxFileBytes = 110L * 1024 * 1024; // attachments up to 100 MB, sealed
    public const int MaxPayloadChars = 2_000_000;
    public const int MaxSpaceMembers = 50;

    /// <summary>3–32 characters: lowercase letters, digits, dot, dash and underscore.</summary>
    public static string? NormalizeUsername(string? name)
    {
        string n = (name ?? "").Trim().ToLowerInvariant();
        if (n.Length is < 3 or > 32) return null;
        return n.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '-' or '_') ? n : null;
    }

    /// <summary>Collection names: lowercase letters, digits and dashes, up to 40 characters.</summary>
    public static bool IsValidCollection(string? c) =>
        !string.IsNullOrEmpty(c) && c.Length <= 40 && c.All(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    /// <summary>Record ids and file names: letters, digits, dot, dash, underscore and slash; up to 200 characters.</summary>
    public static bool IsValidId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= 200 && !id.Contains("..") &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' or '/');
}
