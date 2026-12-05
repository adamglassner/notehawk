using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using NoteHawk.Sync;

namespace NoteHawk.Server;

public sealed record AdminSpaceRow(string Id, string Owner, int Members, int Pending, long Records, long Files, long FileBytes, DateTime CreatedAt, DateTime? ChangedAt);

/// <summary>
/// Shared notebooks ("spaces"). The owner creates a space and invites people as editors or viewers; each member gets
/// the space key wrapped for them (the server can't open it). Records and files in a space work like a user's own:
/// every change gets the space's next sequence number, and the newer change wins.
/// </summary>
public sealed class SpaceStore(Db db, ServerConfig config, ActivityLog activity)
{
    // ----- Keys -----

    public MyKeyResponse MyKey(long userId)
    {
        using var c = db.Open();
        var row = Db.Query(c, "SELECT public_key, wrapped_private_key FROM user_keys WHERE user_id = $userId",
            r => new MyKeyResponse(r.GetString(0), r.GetString(1)), new { userId });
        return row.Count > 0 ? row[0] : new MyKeyResponse(null, null);
    }

    /// <summary>Stores the user's key pair. It can only be set once (members' copies of space keys depend on it).</summary>
    public void SetKey(long userId, UserKeyRequest r)
    {
        if (!SyncSharing.IsPublicKey(r.PublicKey)) throw new ApiProblem(400, "bad_request", "That isn't a sharing key.");
        if (r.WrappedPrivateKey == null || !r.WrappedPrivateKey.StartsWith("v1.") || r.WrappedPrivateKey.Length > 2000)
            throw new ApiProblem(400, "bad_request", "Invalid private key.");
        using var c = db.Open();
        var existing = Db.Scalar(c, "SELECT public_key FROM user_keys WHERE user_id = $userId", new { userId }) as string;
        if (existing != null && existing != r.PublicKey)
            throw new ApiProblem(409, "key_exists", "This account already has a sharing key. Sign in again to get it.");
        Db.Exec(c, """
            INSERT INTO user_keys(user_id, public_key, wrapped_private_key, updated_at) VALUES($userId, $pk, $wpk, $now)
            ON CONFLICT(user_id) DO UPDATE SET wrapped_private_key = excluded.wrapped_private_key, updated_at = excluded.updated_at
            """, new { userId, pk = r.PublicKey, wpk = r.WrappedPrivateKey, now = Db.Now() });
    }

    public UserKeyResponse? UserKey(string username)
    {
        string? name = Protocol.NormalizeUsername(username);
        if (name == null) return null;
        using var c = db.Open();
        var row = Db.Query(c, "SELECT u.username, k.public_key FROM users u JOIN user_keys k ON k.user_id = u.id WHERE u.username = $name AND u.disabled = 0",
            r => new UserKeyResponse(r.GetString(0), r.GetString(1)), new { name });
        return row.Count > 0 ? row[0] : null;
    }

    // ----- Spaces -----

    public SpacesResponse List(long userId)
    {
        using var c = db.Open();
        var mine = Db.Query(c, """
            SELECT s.id, o.username, m.role, m.accepted, s.name, m.wrapped_key, m.wrapped_by, s.seq, s.created_at
            FROM space_members m JOIN spaces s ON s.id = m.space_id JOIN users o ON o.id = s.owner_id
            WHERE m.user_id = $userId ORDER BY s.created_at
            """, r => (Id: r.GetString(0), Owner: r.GetString(1), Role: r.GetString(2), Accepted: r.GetInt64(3) != 0, Name: r.GetString(4),
                       Wrapped: r.GetString(5), By: r.GetString(6), Seq: r.GetInt64(7), Created: Db.Date(r, 8) ?? DateTime.UtcNow), new { userId });
        var list = new List<SpaceInfo>();
        foreach (var s in mine)
            list.Add(new SpaceInfo(s.Id, s.Owner, s.Role, s.Accepted, s.Name, s.Wrapped, s.By, s.Seq, s.Created, Members(c, s.Id)));
        return new SpacesResponse(list);
    }

    private static List<SpaceMember> Members(SqliteConnection c, string spaceId, SqliteTransaction? tx = null) =>
        Db.Query(c, """
            SELECT u.username, m.role, m.accepted FROM space_members m JOIN users u ON u.id = m.user_id
            WHERE m.space_id = $spaceId ORDER BY CASE m.role WHEN 'owner' THEN 0 ELSE 1 END, u.username
            """, r => new SpaceMember(r.GetString(0), r.GetString(1), r.GetInt64(2) != 0), new { spaceId }, tx);

    public SpaceInfo Create(SessionUser u, CreateSpaceRequest r)
    {
        if (!Protocol.IsValidId(r.Id) || r.Id.Contains('/')) throw new ApiProblem(400, "bad_request", "Invalid space id.");
        RequireSealed(r.Name, "name");
        RequireSealed(r.WrappedKey, "wrappedKey");
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        if (Db.Scalar(c, "SELECT 1 FROM spaces WHERE id = $id", new { id = r.Id }, tx) != null)
            throw new ApiProblem(409, "exists", "That notebook is already shared.");
        string now = Db.Now();
        Db.Exec(c, "INSERT INTO spaces(id, owner_id, name, seq, created_at, changed_at) VALUES($id, $owner, $name, 0, $now, $now)",
            new { id = r.Id, owner = u.UserId, name = r.Name, now }, tx);
        Db.Exec(c, "INSERT INTO space_members(space_id, user_id, role, wrapped_key, wrapped_by, accepted, invited_at) VALUES($id, $user, 'owner', $wk, '', 1, $now)",
            new { id = r.Id, user = u.UserId, wk = r.WrappedKey, now }, tx);
        tx.Commit();
        activity.Add("share", u.Username, $"{u.Username} shared a notebook");
        return new SpaceInfo(r.Id, u.Username, Roles.Owner, true, r.Name, r.WrappedKey, "", 0, DateTime.UtcNow, [new SpaceMember(u.Username, Roles.Owner, true)]);
    }

    public void Rename(SessionUser u, string id, RenameSpaceRequest r)
    {
        RequireSealed(r.Name, "name");
        using var c = db.Open();
        RequireOwner(c, id, u.UserId);
        Db.Exec(c, "UPDATE spaces SET name = $name, changed_at = $now WHERE id = $id", new { id, name = r.Name, now = Db.Now() });
    }

    /// <summary>Stops sharing: deletes the space, its records and files for everyone.</summary>
    public void Delete(SessionUser u, string id)
    {
        using (var c = db.Open())
        {
            RequireOwner(c, id, u.UserId);
            Db.Exec(c, "DELETE FROM spaces WHERE id = $id", new { id });
        }
        DeleteFolder(id);
        activity.Add("share", u.Username, $"{u.Username} stopped sharing a notebook");
    }

    public void AddMember(SessionUser u, string id, AddMemberRequest r)
    {
        if (!Roles.IsValidMemberRole(r.Role)) throw new ApiProblem(400, "bad_role", "People can be editors or viewers.");
        RequireSealed(r.WrappedKey, "wrappedKey");
        string? name = Protocol.NormalizeUsername(r.Username);
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        RequireOwner(c, id, u.UserId, tx);
        var target = name == null ? null : Db.Scalar(c, "SELECT id FROM users WHERE username = $name AND disabled = 0", new { name }, tx) as long?;
        if (target == null) throw new ApiProblem(404, "no_user", $"There's no one called \"{r.Username}\" on this server.");
        if (target == u.UserId) throw new ApiProblem(400, "self", "You already own this notebook.");
        long count = (long)Db.Scalar(c, "SELECT COUNT(*) FROM space_members WHERE space_id = $id", new { id }, tx)!;
        bool existing = Db.Scalar(c, "SELECT 1 FROM space_members WHERE space_id = $id AND user_id = $target", new { id, target }, tx) != null;
        if (!existing && count >= Protocol.MaxSpaceMembers) throw new ApiProblem(403, "too_many", $"A notebook can be shared with up to {Protocol.MaxSpaceMembers - 1} people.");
        Db.Exec(c, """
            INSERT INTO space_members(space_id, user_id, role, wrapped_key, wrapped_by, accepted, invited_at) VALUES($id, $target, $role, $wk, $by, 0, $now)
            ON CONFLICT(space_id, user_id) DO UPDATE SET role = excluded.role
            """, new { id, target, role = r.Role, wk = r.WrappedKey, by = u.Username, now = Db.Now() }, tx);
        tx.Commit();
        activity.Add("share", u.Username, $"{u.Username} shared a notebook with {name} ({(r.Role == Roles.Edit ? "can edit" : "can view")})");
    }

    public void SetRole(SessionUser u, string id, string username, SetRoleRequest r)
    {
        if (!Roles.IsValidMemberRole(r.Role)) throw new ApiProblem(400, "bad_role", "People can be editors or viewers.");
        using var c = db.Open();
        RequireOwner(c, id, u.UserId);
        long target = MemberId(c, id, username);
        Db.Exec(c, "UPDATE space_members SET role = $role WHERE space_id = $id AND user_id = $target AND role <> 'owner'", new { id, target, role = r.Role });
    }

    /// <summary>The owner removes someone, or a member leaves (removes themselves).</summary>
    public void RemoveMember(SessionUser u, string id, string username)
    {
        using var c = db.Open();
        long target = MemberId(c, id, username);
        if (target != u.UserId) RequireOwner(c, id, u.UserId);
        string? role = Db.Scalar(c, "SELECT role FROM space_members WHERE space_id = $id AND user_id = $target", new { id, target }) as string;
        if (role == Roles.Owner) throw new ApiProblem(400, "owner", "The owner can't leave their own notebook. Stop sharing it instead.");
        Db.Exec(c, "DELETE FROM space_members WHERE space_id = $id AND user_id = $target", new { id, target });
    }

    public void Accept(SessionUser u, string id, AcceptSpaceRequest r)
    {
        using var c = db.Open();
        if (Db.Scalar(c, "SELECT role FROM space_members WHERE space_id = $id AND user_id = $user", new { id, user = u.UserId }) == null)
            throw new ApiProblem(404, "not_found", "That shared notebook isn't available any more.");
        if (r.WrappedKey != null)
        {
            RequireSealed(r.WrappedKey, "wrappedKey");
            Db.Exec(c, "UPDATE space_members SET accepted = 1, wrapped_key = $wk, wrapped_by = '' WHERE space_id = $id AND user_id = $user", new { id, user = u.UserId, wk = r.WrappedKey });
        }
        else Db.Exec(c, "UPDATE space_members SET accepted = 1 WHERE space_id = $id AND user_id = $user", new { id, user = u.UserId });
    }

    // ----- Records -----

    public ChangesResponse Changes(SessionUser u, string id, long since)
    {
        using var c = db.Open();
        RequireMember(c, id, u.UserId, write: false);
        var list = Db.Query(c, """
            SELECT collection, id, seq, modified, deleted, payload FROM space_records
            WHERE space_id = $id AND seq > $since ORDER BY seq LIMIT $limit
            """, r => new Change(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4) != 0, r.IsDBNull(5) ? null : r.GetString(5)),
            new { id, since, limit = Protocol.MaxPullBatch + 1 });
        bool more = list.Count > Protocol.MaxPullBatch;
        if (more) list.RemoveAt(list.Count - 1);
        long latest = (long)Db.Scalar(c, "SELECT seq FROM spaces WHERE id = $id", new { id })!;
        return new ChangesResponse(list, latest, more);
    }

    public PushResponse Push(SessionUser u, string id, PushRequest request)
    {
        if (request.Changes == null || request.Changes.Count == 0)
        {
            using var c0 = db.Open();
            RequireMember(c0, id, u.UserId, write: true);
            return new PushResponse([], (long)Db.Scalar(c0, "SELECT seq FROM spaces WHERE id = $id", new { id })!);
        }
        if (request.Changes.Count > Protocol.MaxPushBatch)
            throw new ApiProblem(400, "too_many", $"Send at most {Protocol.MaxPushBatch} changes at a time.");
        foreach (var ch in request.Changes)
        {
            if (!Protocol.IsValidCollection(ch.Collection) || !Protocol.IsValidId(ch.Id))
                throw new ApiProblem(400, "bad_request", "Invalid collection or id.");
            if (!ch.Deleted && (ch.Payload == null || !ch.Payload.StartsWith("v1.") || ch.Payload.Length > Protocol.MaxPayloadChars))
                throw new ApiProblem(400, "bad_request", $"Invalid payload for {ch.Collection}/{ch.Id}.");
        }
        var results = new List<PushResult>();
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        // People who can only view may still comment (1.2): a push of comments alone needs membership, not edit rights.
        bool commentsOnly = request.Changes.All(ch => ch.Collection == "comments");
        RequireMember(c, id, u.UserId, write: !commentsOnly, tx);
        long seq = (long)Db.Scalar(c, "SELECT seq FROM spaces WHERE id = $id", new { id }, tx)!;
        foreach (var ch in request.Changes)
        {
            var existing = Db.Query(c, "SELECT modified, seq FROM space_records WHERE space_id = $id AND collection = $col AND id = $rid",
                r => (Modified: r.GetInt64(0), Seq: r.GetInt64(1)), new { id, col = ch.Collection, rid = ch.Id }, tx);
            if (existing.Count > 0 && existing[0].Modified > ch.Modified)
            {
                results.Add(new PushResult(ch.Collection, ch.Id, "stale", existing[0].Seq));
                continue;
            }
            seq++;
            Db.Exec(c, """
                INSERT INTO space_records(space_id, collection, id, seq, modified, deleted, payload, changed_by) VALUES($id, $col, $rid, $seq, $modified, $deleted, $payload, $user)
                ON CONFLICT(space_id, collection, id) DO UPDATE SET seq = excluded.seq, modified = excluded.modified, deleted = excluded.deleted,
                    payload = excluded.payload, changed_by = excluded.changed_by
                """, new { id, col = ch.Collection, rid = ch.Id, seq, modified = ch.Modified, deleted = ch.Deleted ? 1 : 0, payload = ch.Deleted ? null : ch.Payload, user = u.UserId }, tx);
            results.Add(new PushResult(ch.Collection, ch.Id, "ok", seq));
        }
        Db.Exec(c, "UPDATE spaces SET seq = $seq, changed_at = $now WHERE id = $id", new { seq, id, now = Db.Now() }, tx);
        tx.Commit();
        return new PushResponse(results, seq);
    }

    // ----- Files -----

    private string Folder(string spaceId) => Path.Combine(config.DataFolder, "spaces", Hash(spaceId));
    private string FilePath(string spaceId, string name) => Path.Combine(Folder(spaceId), Hash(name));
    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    public async Task SaveFile(SessionUser u, string spaceId, string name, Stream body, CancellationToken ct)
    {
        if (!Protocol.IsValidId(name)) throw new ApiProblem(400, "bad_request", "Invalid file name.");
        using (var c = db.Open()) RequireMember(c, spaceId, u.UserId, write: true);
        Directory.CreateDirectory(Folder(spaceId));
        string path = FilePath(spaceId, name), temp = path + ".upload";
        long size = 0;
        await using (var file = File.Create(temp))
        {
            var buffer = new byte[81920];
            int n;
            while ((n = await body.ReadAsync(buffer, ct)) > 0)
            {
                size += n;
                if (size > Protocol.MaxFileBytes)
                {
                    file.Close();
                    File.Delete(temp);
                    throw new ApiProblem(413, "too_large", $"Files can be up to {Protocol.MaxFileBytes / 1024 / 1024} MB.");
                }
                await file.WriteAsync(buffer.AsMemory(0, n), ct);
            }
        }
        File.Move(temp, path, overwrite: true);
        using var c2 = db.Open();
        Db.Exec(c2, """
            INSERT INTO space_files(space_id, name, size, uploaded_at) VALUES($spaceId, $name, $size, $now)
            ON CONFLICT(space_id, name) DO UPDATE SET size = excluded.size, uploaded_at = excluded.uploaded_at
            """, new { spaceId, name, size, now = Db.Now() });
    }

    public string? FileFor(SessionUser u, string spaceId, string name)
    {
        if (!Protocol.IsValidId(name)) return null;
        using (var c = db.Open()) RequireMember(c, spaceId, u.UserId, write: false);
        string path = FilePath(spaceId, name);
        return File.Exists(path) ? path : null;
    }

    public bool DeleteFile(SessionUser u, string spaceId, string name)
    {
        if (!Protocol.IsValidId(name)) return false;
        using var c = db.Open();
        RequireMember(c, spaceId, u.UserId, write: true);
        string path = FilePath(spaceId, name);
        bool had = File.Exists(path);
        if (had) File.Delete(path);
        return Db.Exec(c, "DELETE FROM space_files WHERE space_id = $spaceId AND name = $name", new { spaceId, name }) > 0 || had;
    }

    private void DeleteFolder(string spaceId)
    {
        try { if (Directory.Exists(Folder(spaceId))) Directory.Delete(Folder(spaceId), recursive: true); }
        catch (IOException) { }
    }

    /// <summary>Before a user is deleted: remove the files of the notebooks they own (the rows go with the user).</summary>
    public void DeleteOwnedBy(long userId)
    {
        using var c = db.Open();
        foreach (var id in Db.Query(c, "SELECT id FROM spaces WHERE owner_id = $userId", r => r.GetString(0), new { userId })) DeleteFolder(id);
    }

    // ----- Web panel -----

    public List<AdminSpaceRow> AdminList()
    {
        using var c = db.Open();
        return Db.Query(c, """
            SELECT s.id, o.username,
                (SELECT COUNT(*) FROM space_members m WHERE m.space_id = s.id AND m.accepted = 1 AND m.role <> 'owner'),
                (SELECT COUNT(*) FROM space_members m WHERE m.space_id = s.id AND m.accepted = 0),
                (SELECT COUNT(*) FROM space_records r WHERE r.space_id = s.id AND r.deleted = 0),
                (SELECT COUNT(*) FROM space_files f WHERE f.space_id = s.id),
                (SELECT COALESCE(SUM(size), 0) FROM space_files f WHERE f.space_id = s.id),
                s.created_at, s.changed_at
            FROM spaces s JOIN users o ON o.id = s.owner_id ORDER BY s.created_at DESC
            """, r => new AdminSpaceRow(r.GetString(0), r.GetString(1), (int)r.GetInt64(2), (int)r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6),
                Db.Date(r, 7) ?? DateTime.UtcNow, Db.Date(r, 8)));
    }

    public (long Spaces, long Members, long Records, long FileBytes) Totals()
    {
        using var c = db.Open();
        return ((long)Db.Scalar(c, "SELECT COUNT(*) FROM spaces")!,
                (long)Db.Scalar(c, "SELECT COUNT(*) FROM space_members WHERE role <> 'owner'")!,
                (long)Db.Scalar(c, "SELECT COUNT(*) FROM space_records WHERE deleted = 0")!,
                (long)Db.Scalar(c, "SELECT COALESCE(SUM(size), 0) FROM space_files")!);
    }

    /// <summary>The admin stops sharing a notebook (for everyone). The owner keeps their own copy on their PCs.</summary>
    public void AdminDelete(string id)
    {
        using (var c = db.Open()) Db.Exec(c, "DELETE FROM spaces WHERE id = $id", new { id });
        DeleteFolder(id);
    }

    // ----- Checks -----

    private static void RequireSealed(string? v, string field)
    {
        if (v == null || !v.StartsWith("v1.") || v.Length > 4000) throw new ApiProblem(400, "bad_request", $"Invalid {field}.");
    }

    private static void RequireOwner(SqliteConnection c, string id, long userId, SqliteTransaction? tx = null)
    {
        var owner = Db.Scalar(c, "SELECT owner_id FROM spaces WHERE id = $id", new { id }, tx);
        if (owner == null) throw new ApiProblem(404, "not_found", "That shared notebook isn't available any more.");
        if ((long)owner != userId) throw new ApiProblem(403, "not_owner", "Only the person who shared this notebook can do that.");
    }

    private static void RequireMember(SqliteConnection c, string id, long userId, bool write, SqliteTransaction? tx = null)
    {
        var row = Db.Query(c, "SELECT role, accepted FROM space_members WHERE space_id = $id AND user_id = $userId",
            r => (Role: r.GetString(0), Accepted: r.GetInt64(1) != 0), new { id, userId }, tx);
        if (row.Count == 0) throw new ApiProblem(404, "not_found", "That shared notebook isn't available any more.");
        if (!row[0].Accepted) throw new ApiProblem(403, "not_accepted", "Accept the invitation first.");
        if (write && !Roles.CanWrite(row[0].Role)) throw new ApiProblem(403, "view_only", "You can view this notebook but not change it.");
    }

    private static long MemberId(SqliteConnection c, string id, string username)
    {
        string? name = Protocol.NormalizeUsername(username);
        var found = name == null ? null : Db.Scalar(c, "SELECT u.id FROM space_members m JOIN users u ON u.id = m.user_id WHERE m.space_id = $id AND u.username = $name", new { id, name });
        if (found == null) throw new ApiProblem(404, "not_found", $"{username} isn't in this shared notebook.");
        return (long)found;
    }
}
