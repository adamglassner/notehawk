using NoteHawk.Sync;

namespace NoteHawk.Server;

/// <summary>The API the NoteHawk app uses: /api/v1/… (see server/PROTOCOL.md).</summary>
public static class ClientApi
{
    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/info", (SettingsStore s, ServiceState state) =>
            new ServerInfo(s.ServerName, ServiceState.Version, s.OpenSignup, state.Running, Protocol.Version));

        // ----- Accounts -----

        api.MapPost("/auth/prelogin", (PreloginRequest r, Accounts a) => a.Prelogin(r.Username));

        api.MapPost("/auth/register", (RegisterRequest r, Accounts a, LoginThrottle t, HttpContext http) =>
        {
            string ip = Ip(http);
            if (t.IsLocked("signup:" + ip)) throw TooMany();
            try { return a.Register(r, ip); }
            catch (ApiProblem p) when (p.Error is "bad_invite" or "invite_required") { t.Fail("signup:" + ip); throw; }
        });

        api.MapPost("/auth/login", (LoginRequest r, Accounts a, LoginThrottle t, HttpContext http) =>
        {
            string ip = Ip(http), user = "user:" + (r.Username ?? "").Trim().ToLowerInvariant();
            if (t.IsLocked(user, "ip:" + ip)) throw TooMany();
            try
            {
                var session = a.Login(r, ip);
                t.Succeed(user);
                return session;
            }
            catch (ApiProblem p) when (p.Status == 401) { t.Fail(user, "ip:" + ip); throw; }
        });

        api.MapPost("/auth/recover/start", (RecoveryStartRequest r, Accounts a, LoginThrottle t, HttpContext http) =>
        {
            string ip = Ip(http), user = "recover:" + (r.Username ?? "").Trim().ToLowerInvariant();
            if (t.IsLocked(user, "ip:" + ip)) throw TooMany();
            try { return a.RecoveryStart(r); }
            catch (ApiProblem p) when (p.Status == 401) { t.Fail(user, "ip:" + ip); throw; }
        });

        api.MapPost("/auth/recover/finish", (RecoveryFinishRequest r, Accounts a, LoginThrottle t, HttpContext http) =>
        {
            string ip = Ip(http), user = "recover:" + (r.Username ?? "").Trim().ToLowerInvariant();
            if (t.IsLocked(user, "ip:" + ip)) throw TooMany();
            try { return a.RecoveryFinish(r, ip); }
            catch (ApiProblem p) when (p.Status == 401) { t.Fail(user, "ip:" + ip); throw; }
        });

        api.MapPost("/auth/password", (ChangePasswordRequest r, Accounts a, HttpContext http) =>
        {
            a.ChangePassword(User(http), r);
            return Results.Ok(new { ok = true });
        });

        api.MapPost("/auth/logout", (Accounts a, HttpContext http) =>
        {
            a.Logout(User(http));
            return Results.Ok(new { ok = true });
        });

        api.MapGet("/account", (Accounts a, HttpContext http) => a.Account(User(http)));

        api.MapDelete("/account/devices/{id}", (string id, Accounts a, HttpContext http) =>
            a.SignOutDevice(User(http), id) ? Results.Ok(new { ok = true }) : throw new ApiProblem(404, "not_found", "No such device."));

        // ----- Sync -----

        api.MapGet("/sync/changes", (long? since, SyncStore sync, ServiceState state, HttpContext http) =>
        {
            var u = User(http);
            state.CountSync(u.Username);
            return sync.Changes(u.UserId, since ?? 0);
        });

        api.MapPost("/sync/push", (PushRequest r, SyncStore sync, ServiceState state, HttpContext http) =>
        {
            var u = User(http);
            state.CountSync(u.Username);
            return sync.Push(u.UserId, r);
        });

        // ----- Files -----

        api.MapPut("/files/{**name}", async (string name, SyncStore sync, HttpContext http) =>
        {
            var u = User(http);
            await sync.SaveFile(u.UserId, Uri.UnescapeDataString(name), http.Request.Body, http.RequestAborted);
            return Results.Ok(new { ok = true });
        });

        api.MapMethods("/files/{**name}", ["GET", "HEAD"], (string name, SyncStore sync, HttpContext http) =>
        {
            var u = User(http);
            string? path = sync.FileFor(u.UserId, Uri.UnescapeDataString(name));
            if (path == null) throw new ApiProblem(404, "not_found", "No such file.");
            return Results.File(path, "application/octet-stream");
        });

        api.MapDelete("/files/{**name}", (string name, SyncStore sync, HttpContext http) =>
        {
            var u = User(http);
            return sync.DeleteFile(u.UserId, Uri.UnescapeDataString(name)) ? Results.Ok(new { ok = true }) : throw new ApiProblem(404, "not_found", "No such file.");
        });

        MapSharing(api);
    }

    /// <summary>Shared notebooks: sharing keys, spaces, members, and each space's records and files.</summary>
    private static void MapSharing(RouteGroupBuilder api)
    {
        api.MapGet("/keys/me", (SpaceStore s, HttpContext http) => s.MyKey(User(http).UserId));
        api.MapPut("/keys", (UserKeyRequest r, SpaceStore s, HttpContext http) =>
        {
            s.SetKey(User(http).UserId, r);
            return Results.Ok(new { ok = true });
        });
        api.MapGet("/users/{name}/key", (string name, SpaceStore s, HttpContext http) =>
        {
            User(http);
            return s.UserKey(name) is { } key ? Results.Ok(key) : throw new ApiProblem(404, "no_user", $"There's no one called \"{name}\" on this server, or they haven't set up sharing yet (they need NoteHawk 0.6 or later, signed in).");
        });

        api.MapGet("/spaces", (SpaceStore s, HttpContext http) => s.List(User(http).UserId));
        api.MapPost("/spaces", (CreateSpaceRequest r, SpaceStore s, HttpContext http) => s.Create(User(http), r));
        api.MapPut("/spaces/{id}", (string id, RenameSpaceRequest r, SpaceStore s, HttpContext http) =>
        {
            s.Rename(User(http), id, r);
            return Results.Ok(new { ok = true });
        });
        api.MapDelete("/spaces/{id}", (string id, SpaceStore s, HttpContext http) =>
        {
            s.Delete(User(http), id);
            return Results.Ok(new { ok = true });
        });
        api.MapPost("/spaces/{id}/members", (string id, AddMemberRequest r, SpaceStore s, HttpContext http) =>
        {
            s.AddMember(User(http), id, r);
            return Results.Ok(new { ok = true });
        });
        api.MapPut("/spaces/{id}/members/{username}", (string id, string username, SetRoleRequest r, SpaceStore s, HttpContext http) =>
        {
            s.SetRole(User(http), id, username, r);
            return Results.Ok(new { ok = true });
        });
        api.MapDelete("/spaces/{id}/members/{username}", (string id, string username, SpaceStore s, HttpContext http) =>
        {
            s.RemoveMember(User(http), id, username);
            return Results.Ok(new { ok = true });
        });
        api.MapPost("/spaces/{id}/accept", (string id, AcceptSpaceRequest r, SpaceStore s, HttpContext http) =>
        {
            s.Accept(User(http), id, r);
            return Results.Ok(new { ok = true });
        });
        api.MapGet("/spaces/{id}/changes", (string id, long? since, SpaceStore s, ServiceState state, HttpContext http) =>
        {
            var u = User(http);
            state.CountSync(u.Username);
            return s.Changes(u, id, since ?? 0);
        });
        api.MapPost("/spaces/{id}/push", (string id, PushRequest r, SpaceStore s, ServiceState state, HttpContext http) =>
        {
            var u = User(http);
            state.CountSync(u.Username);
            return s.Push(u, id, r);
        });
        api.MapPut("/spaces/{id}/files/{**name}", async (string id, string name, SpaceStore s, HttpContext http) =>
        {
            await s.SaveFile(User(http), id, Uri.UnescapeDataString(name), http.Request.Body, http.RequestAborted);
            return Results.Ok(new { ok = true });
        });
        api.MapMethods("/spaces/{id}/files/{**name}", ["GET", "HEAD"], (string id, string name, SpaceStore s, HttpContext http) =>
        {
            string? path = s.FileFor(User(http), id, Uri.UnescapeDataString(name));
            if (path == null) throw new ApiProblem(404, "not_found", "No such file.");
            return Results.File(path, "application/octet-stream");
        });
        api.MapDelete("/spaces/{id}/files/{**name}", (string id, string name, SpaceStore s, HttpContext http) =>
            s.DeleteFile(User(http), id, Uri.UnescapeDataString(name)) ? Results.Ok(new { ok = true }) : throw new ApiProblem(404, "not_found", "No such file."));
    }

    /// <summary>The signed-in user (set by the auth middleware), or a 401.</summary>
    private static SessionUser User(HttpContext http) =>
        http.Items["user"] as SessionUser ?? throw new ApiProblem(401, "unauthorized", "You're signed out. Sign in again to keep syncing.");

    public static string Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static ApiProblem TooMany() => new(429, "too_many_attempts", "Too many tries. Wait 15 minutes and try again.");
}
