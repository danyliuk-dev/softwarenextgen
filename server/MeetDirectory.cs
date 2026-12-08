using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

// Email possession enrolls a device. Guest credentials are independent of host licensing.
static class MeetDirectory
{
    internal record Enroll(string Email, string Name);
    internal record Confirm(Guid Challenge, string Code);
    internal record Admission(string Room, string? Ticket = null);
    internal record Dismiss(Guid Id);
    internal record Visibility(bool Visible);
    internal static void Map(WebApplication app)
    {
        var group = app.MapGroup("/api/meet/devices");
        group.MapPost("/enroll", Begin).RequireRateLimiting("meet-invitations");
        group.MapPost("/confirm", Verify).RequireRateLimiting("meet-invitations");
        group.MapPost("/status", Status);
        group.MapPost("/presence", Presence);
        group.MapPost("/contacts", Contacts).RequireRateLimiting("license");
        group.MapPost("/dismiss", Ignore);
        group.MapPost("/handoff", Handoff);
        group.MapPost("/exchange", Exchange);
        group.MapPost("/ticket", Ticket);
        group.MapPost("/redeem", Redeem);
        group.MapPost("/forget", Forget);
    }
    internal static string? Email(string? raw)
    {
        var value = raw?.Trim();
        return value is { Length: > 0 and <= 254 } && !value.Any(char.IsControl) &&
            MailAddress.TryCreate(value, out var address) && address.Address == value ? value.ToLowerInvariant() : null;
    }
    static async Task<IResult> Begin(Enroll input, Store db, IConfiguration config, IHttpClientFactory clients, CancellationToken ct)
    {
        var email = Email(input.Email);
        if (email is null || input.Name is not { Length: > 0 and <= 80 } || input.Name.Any(char.IsControl)) return Results.BadRequest();
        if (config["Mail:Enabled"] != "true") return Results.StatusCode(503);
        var id = Guid.NewGuid();
        var code = RandomNumberGenerator.GetInt32(10000000,100000000).ToString();
        var rows = await db.Rows("""
            INSERT INTO meet_enroll(email,id,name,code_hash,expires,tries) VALUES($1,$2,$3,$4,now()+interval '10 minutes',0)
            ON CONFLICT(email) DO UPDATE SET id=excluded.id,name=excluded.name,code_hash=excluded.code_hash,expires=excluded.expires,tries=0
            WHERE meet_enroll.expires < now()+interval '9 minutes' RETURNING id
            """,email,id,input.Name,Auth.Hash(id+":"+code));
        if (rows.Count == 0) return Results.StatusCode(429);
        var error = await PortalMail.Send(clients,config,email,"Verify your Nextgen Meet device",
            $"Enter {code} in Nextgen Meet to register {input.Name}. The code expires in 10 minutes.",ct);
        return error.Length == 0 ? Results.Ok(new {challenge=id}) : Results.StatusCode(502);
    }
    static async Task<IResult> Verify(Confirm input, Store db,HttpContext ctx)
    {
        if (input.Code is not {Length:8}) return Results.BadRequest();
        var token=Auth.Token();
        var rows=await db.Rows("""
            WITH attempt AS (
              UPDATE meet_enroll SET tries=tries+1, expires=CASE WHEN code_hash=$2 THEN now() ELSE expires END
              WHERE id=$1 AND expires>now() AND tries<5 RETURNING email,name,code_hash
            ) INSERT INTO meet_devices(id,email,name,token_hash,seen)
            SELECT $3,email,name,$4,now() FROM attempt WHERE code_hash=$2 RETURNING id
            """,input.Challenge,Auth.Hash(input.Challenge+":"+input.Code),Guid.NewGuid(),Auth.Hash(token));
        if(rows.Count!=1)return Results.Unauthorized();
        if(ctx.Request.Query["browser"]=="1"){
            if(ctx.Request.Headers["X-Meet-Device"]!="1")return Results.BadRequest();
            ctx.Response.Cookies.Append("__Host-meet-device",token,new CookieOptions {Secure=true,HttpOnly=true,SameSite=SameSiteMode.Strict,Path="/",MaxAge=TimeSpan.FromDays(90),IsEssential=true});
            return Results.Ok(new {registered=true});
        }
        return Results.Ok(new {token});
    }
    static string Credential(HttpContext ctx) {
        var token=Licenses.Bearer(ctx);
        if(token.Length==64)return token;
        // Custom header makes cookie-authenticated mutations same-origin.
        return ctx.Request.Headers["X-Meet-Device"]=="1" ? ctx.Request.Cookies["__Host-meet-device"] ?? "" : "";
    }
    static async Task<object[]?> Device(HttpContext ctx,Store db)
    {
        var token=Credential(ctx);
        if (token.Length!=64) return null;
        var rows=await db.Rows("UPDATE meet_devices SET seen=now() WHERE token_hash=$1 RETURNING id,email,share_presence",Auth.Hash(token));
        return rows.FirstOrDefault();
    }
    static async Task<IResult> Presence(Visibility input,HttpContext ctx,Store db)
    {
        var d=await Device(ctx,db);
        if(d is null)return Results.Unauthorized();
        await db.Exec("UPDATE meet_devices SET share_presence=$1 WHERE id=$2",input.Visible,d[0]);
        return Results.NoContent();
    }
    static async Task<IResult> Contacts(HttpContext ctx,Store db)
    {
        var token=Licenses.Bearer(ctx);
        if(token.Length!=64 || !await Licenses.VerifyProof(ctx,db,token,"meet-contacts")) return Results.Unauthorized();
        var rows=await db.Rows("""
            SELECT i.email,bool_or(d.seen>now()-interval '90 seconds') FROM meet_device_invites i
            LEFT JOIN meet_devices d ON d.email=i.email AND d.share_presence AND (i.device IS NULL OR d.id=i.device)
            WHERE i.host_hash=$1 AND i.expires>now() GROUP BY i.email ORDER BY max(i.expires) DESC LIMIT 64
            """,Auth.Hash(token));
        return Results.Ok(new {contacts=rows.Select(r=>new {email=r[0],online=r[1] is bool available ? (bool?)available : null})});
    }
    static async Task<IResult> Status(HttpContext ctx,Store db,IDataProtectionProvider protection)
    {
        var device=await Device(ctx,db);
        if (device is null) return Results.Unauthorized();
        var devices=await db.Rows("SELECT id,name,seen>now()-interval '90 seconds' FROM meet_devices WHERE email=$1 ORDER BY name,id",device[1]);
        var invites=await db.Rows("""
            SELECT i.id,i.link,i.sender FROM meet_device_invites i WHERE i.email=$1 AND (i.device IS NULL OR i.device=$2)
            AND i.expires>now() AND NOT EXISTS(SELECT 1 FROM meet_dismissed d WHERE d.offer=i.id AND d.device=$2)
            ORDER BY i.expires DESC LIMIT 32
            """,device[1],device[0]);
        var protector=protection.CreateProtector("Meet.DeviceInvitation.v1");
        return Results.Ok(new {id=device[0],email=device[1],sharePresence=device[2],devices=devices.Select(d=>new {id=d[0],name=d[1],online=d[2]}),
            invitations=invites.Select(i=>new {id=i[0],link=protector.Unprotect((string)i[1]),sender=i[2]})});
    }
    static async Task<IResult> Ignore(Dismiss input,HttpContext ctx,Store db)
    {
        var d=await Device(ctx,db);
        if(d is null)return Results.Unauthorized();
        await db.Exec("INSERT INTO meet_dismissed SELECT id,$2 FROM meet_device_invites WHERE id=$1 AND email=$3 AND (device IS NULL OR device=$2) ON CONFLICT DO NOTHING",input.Id,d[0],d[1]);
        return Results.NoContent();
    }
    static async Task<IResult> Forget(HttpContext ctx,Store db)
    {
        var token=Credential(ctx);
        if(token.Length!=64)return Results.Unauthorized();
        await db.Exec("DELETE FROM meet_devices WHERE token_hash=$1",Auth.Hash(token));
        ctx.Response.Cookies.Delete("__Host-meet-device",new CookieOptions {Secure=true,Path="/"});
        return Results.NoContent();
    }
    static async Task<IResult> Handoff(Admission input,HttpContext ctx,Store db)
    {
        var d=await Device(ctx,db);
        if(d is null)return Results.Unauthorized();
        var code=Auth.Token();
        await db.Exec("DELETE FROM meet_handoffs WHERE expires<now()");
        var rows=await db.Rows("""
            INSERT INTO meet_handoffs(code_hash,offer,device,expires)
            SELECT $1,id,$2,now()+interval '90 seconds' FROM meet_device_invites
            WHERE room=$3 AND email=$4 AND (device IS NULL OR device=$2) AND expires>now()
            ORDER BY expires DESC LIMIT 1 RETURNING offer
            """,Auth.Hash(code),d[0],input.Room,d[1]);
        return rows.Count==1 ? Results.Ok(new {code}) : Results.StatusCode(403);
    }
    static async Task<IResult> Exchange(Admission input,Store db)
    {
        if(input.Ticket is not {Length:64}) return Results.BadRequest();
        var token=Auth.Token();
        var rows=await db.Rows("""
            WITH claimed AS (DELETE FROM meet_handoffs h USING meet_device_invites i
                WHERE h.code_hash=$1 AND h.offer=i.id AND i.room=$2 AND i.expires>now() AND h.expires>now()
                RETURNING h.offer,h.device)
            INSERT INTO meet_delegations SELECT $3,offer,device FROM claimed RETURNING offer
            """,Auth.Hash(input.Ticket),input.Room,Auth.Hash(token));
        return rows.Count==1 ? Results.Ok(new {token}) : Results.Unauthorized();
    }
    static async Task<IResult> Ticket(Admission input,HttpContext ctx,Store db)
    {
        var d=await Device(ctx,db);
        var token=Auth.Token();
        if(d is null) {
            var delegated=await db.Exec("""
                INSERT INTO meet_admissions(token_hash,offer,device,expires)
                SELECT $1,i.id,g.device,now()+interval '45 seconds' FROM meet_delegations g JOIN meet_device_invites i ON i.id=g.offer
                WHERE g.token_hash=$2 AND i.room=$3 AND i.expires>now()
                """,Auth.Hash(token),Auth.Hash(Licenses.Bearer(ctx)),input.Room);
            return delegated==1 ? Results.Ok(new {ticket=token}) : Results.Unauthorized();
        }
        var rows=await db.Rows("""
            INSERT INTO meet_admissions(token_hash,offer,device,expires)
            SELECT $1,id,$2,now()+interval '45 seconds' FROM meet_device_invites
            WHERE room=$3 AND email=$4 AND (device IS NULL OR device=$2) AND expires>now()
            ORDER BY expires DESC LIMIT 1 RETURNING offer
            """,Auth.Hash(token),d[0],input.Room,d[1]);
        return rows.Count==1 ? Results.Ok(new {ticket=token}) : Results.StatusCode(403);
    }
    static async Task<IResult> Redeem(Admission input,HttpContext ctx,Store db)
    {
        var host=Licenses.Bearer(ctx);
        if(host.Length!=64 || input.Ticket is not {Length:64})return Results.Unauthorized();
        var rows=await db.Rows("""
            DELETE FROM meet_admissions t USING meet_device_invites i
            WHERE t.token_hash=$1 AND t.offer=i.id AND t.expires>now() AND i.expires>now()
            AND i.room=$2 AND i.host_hash=$3 RETURNING t.device
            """,Auth.Hash(input.Ticket),input.Room,Auth.Hash(host));
        return rows.Count==1 ? Results.Ok() : Results.Unauthorized();
    }
}
