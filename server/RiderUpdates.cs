using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;

static class RiderUpdates
{
    const string Version="1.4.2";
    const string Name="NetWidgetsDesigner-"+Version+".zip";
    const string Route="/netwidgets/rider";
    const string ObjectKey="NetWidgets/Rider/"+Version+"/"+Name;
    static ITimeLimitedDataProtector Access(IDataProtectionProvider keys)=>keys.CreateProtector("NetWidgets.RiderUpdates.v1").ToTimeLimitedDataProtector();
    public static void Map(WebApplication app)
    {
        app.MapGet(Route+"/updatePlugins.xml",()=>Results.Text(new XElement("plugins",new XElement("plugin",
            new XAttribute("id","com.softwarenextgen.netwidgets"),new XAttribute("version",Version),
            new XAttribute("url","https://softwarenextgen.com"+Route+"/packages/"+Name),
            new XElement("name","NetWidgets Designer"),new XElement("idea-version",new XAttribute("since-build","263"),new XAttribute("until-build","263.*")))).ToString(),"application/xml")).AllowAnonymous();
        app.MapGet(Route+"/download",async(HttpContext c,Files files,Store db)=>{
            await db.Audit(c.User.Identity!.Name!,"netwidgets-rider-download",Version);
            await files.Download(c,ObjectKey,Name);
        }).RequireAuthorization();
        app.MapGet(Route+"/access",(HttpContext c)=>Ui.Page(c,"Connect Rider updates",
            "<p>In Rider, choose Tools → Connect NetWidgets Updates. Generate a code below and paste it into the IDE. Rider stores it in its password manager. The code grants access to NetWidgets Designer plugin updates for 90 days.</p>"+
            Ui.Form(c,Route+"/access","<button>Generate Rider update code</button>"),narrow:true)).RequireAuthorization();
        app.MapPost(Route+"/access",async(HttpContext c,IDataProtectionProvider keys,Store db)=>{
            var user=Licenses.User(c);var account=await db.Rows("SELECT generation FROM users WHERE id=$1 AND enabled",user);
            if(account.Count!=1)return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            string token=Access(keys).Protect(user+"|"+account[0][0],TimeSpan.FromDays(90));
            return Ui.Page(c,"Rider update code","<p>Paste this code into the NetWidgets update dialog in Rider.</p><textarea readonly aria-label='Rider update code'>"+Ui.E(token)+"</textarea>",narrow:true);
        }).RequireAuthorization().RequireRateLimiting("auth");
        app.MapGet(Route+"/packages/{filename}",async(HttpContext c,string filename,Files files,Store db,IDataProtectionProvider keys)=>{
            string? packageVersion=filename switch { Name=>Version, "NetWidgetsDesigner-1.4.1.zip"=>"1.4.1", "NetWidgetsDesigner-1.4.0.zip"=>"1.4.0", "NetWidgetsDesigner-1.3.1.zip"=>"1.3.1", "NetWidgetsDesigner-1.3.0.zip"=>"1.3.0", "NetWidgetsDesigner-1.2.0.zip"=>"1.2.0", "NetWidgetsDesigner-1.1.3.zip"=>"1.1.3", "NetWidgetsDesigner-1.1.2.zip"=>"1.1.2", "NetWidgetsDesigner-1.1.1.zip"=>"1.1.1", "NetWidgetsDesigner-1.1.0.zip"=>"1.1.0", _=>null };
            if(packageVersion==null){c.Response.StatusCode=404;return;}
            var header=c.Request.Headers.Authorization.ToString();
            if(!header.StartsWith("Bearer ",StringComparison.Ordinal)||header.Length>4096){c.Response.StatusCode=401;return;}
            string[] claims;
            try{claims=Access(keys).Unprotect(header[7..]).Split('|');}catch(CryptographicException){c.Response.StatusCode=401;return;}
            if(claims.Length!=2||!Guid.TryParse(claims[0],out var user)||!Guid.TryParse(claims[1],out var generation)){c.Response.StatusCode=403;return;}
            var rows=await db.Rows("SELECT email FROM users WHERE id=$1 AND generation=$2 AND enabled",user,generation);
            if(rows.Count!=1){c.Response.StatusCode=403;return;}
            c.Response.Headers.CacheControl="private, no-store";
            await db.Audit((string)rows[0][0],"netwidgets-rider-update",packageVersion);
            await files.Download(c,$"NetWidgets/Rider/{packageVersion}/{filename}",filename);
        }).AllowAnonymous().RequireRateLimiting("license");
    }
}
