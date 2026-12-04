using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

static class NetWidgetsSite
{
    internal sealed record Asset(string Filename,long Size,string Sha256);
    internal sealed record Release(string Platform,string Version,Asset Installer,Asset Payload);
    static string Root(WebApplication app)=>Path.Combine(app.Configuration["DocsPath"]??Path.Combine(app.Environment.ContentRootPath,"manuals"),"netwidgets");
    static Release[] Releases(WebApplication app)=>JsonSerializer.Deserialize<Release[]>(File.ReadAllText(Path.Combine(Root(app),"releases.json")),JsonSerializerOptions.Web)!;
    static string Label(string rid)=>rid switch {"osx-arm64"=>"macOS · Apple Silicon","win-x64"=>"Windows · x64","linux-x64"=>"Linux · x64",_=>throw new InvalidDataException()};
    static string ObjectKey(Release r,Asset a)=>$"NetWidgets/{r.Version}/{r.Platform}/{a.Filename}";
    static ITimeLimitedDataProtector Codes(IDataProtectionProvider keys)=>keys.CreateProtector("NetWidgets.Install.v1").ToTimeLimitedDataProtector();
    public static void Map(WebApplication app)
    {
        RiderUpdates.Map(app);
        app.MapGet("/products/netwidgets",(HttpContext c)=>{
            var rows=Releases(app);
            var links=string.Join("",rows.Select(r=>"<article class='panel'><h3>"+Label(r.Platform)+"</h3><p>Version "+Ui.E(r.Version)+" · "+(r.Installer.Size/1048576)+" MB</p><a class='button' href='/netwidgets/download/"+r.Platform+"'>Download installer</a><details><summary>SHA-256</summary><code class='checksum'>"+Ui.E(r.Installer.Sha256)+"</code></details><p><a href='/netwidgets/authorize/"+r.Platform+"'>Authorize installation or update</a></p></article>"));
            var docs=JsonSerializer.Deserialize<Portal.Doc[]>(File.ReadAllText(Path.Combine(Root(app),"index.json")))!;
            var guides=string.Concat(docs.Select(d=>"<a href='/docs/netwidgets/"+d.Path+"'>"+Ui.E(d.Title)+"<span>→</span></a>"));
            var account=c.User.Identity?.IsAuthenticated==true?"":"<p><a href='/register'>Register</a> or <a href='/login'>sign in</a> to download and install NetWidgets.</p>";
            return Ui.Page(c,"NetWidgets","<div class='product-overview'><p class='lede'>Build desktop-style interfaces in .NET 10 Blazor. Compose 69 widgets, containers, layouts and spacers with typed C# events. Explore the same controls in Interactive Server, WebAssembly and static rendering.</p><a class='button' href='/docs/netwidgets/getting-started'>Build your first interface</a></div><section class='meet-section'><h2>Inside the gallery</h2><div class='meet-gallery'><figure><img src='/images/netwidgets/shipment-schedule.png' alt='Editable shipment schedule with a fixed header and row numbers'><figcaption>Sort shipments, edit cells and scroll across long delivery instructions.</figcaption></figure><figure><img src='/images/netwidgets/CalendarWidget.webp' alt='Interactive calendar with month navigation'><figcaption>Choose dates and bind changes to your form.</figcaption></figure><figure><img src='/images/netwidgets/ColorDialog.webp' alt='Color selection dialog'><figcaption>Compose dialogs with standard actions and typed results.</figcaption></figure></div></section><section id='rider'><h2>NetWidgets Designer for JetBrains Rider</h2><p>Create Static SSR, WebAssembly and Interactive Server projects from New Solution in Rider 2026.3. Choose File → Install NetWidgets Project Templates to register the templates. Open a Razor page with Tools → Design NetWidgets Page to move groups of widgets, copy layouts between pages and resize grid rows and columns. Bind a C# event or jump to its matching overload. Enter route parameters to preview a running page.</p><a class='button' href='/netwidgets/rider/download'>Download Rider plugin</a> <a href='/netwidgets/rider/access'>Connect Rider updates</a></section><section id='downloads'><h2>Installation and updates</h2>"+account+"<div class='downloads'>"+links+"</div><p><a href='/docs/netwidgets/installation'>Installation guide</a> · <a href='/docs/netwidgets/updates'>Updating and rolling back</a></p></section><section id='documentation'><h2>Documentation</h2><label class='doc-search'>Find a guide<input type='search' data-doc-search></label><p data-doc-count>All guides</p><div class='doc-list'>"+guides+"</div></section>");
        }).AllowAnonymous();
        Release? Find(string platform)=>Releases(app).FirstOrDefault(r=>r.Platform==platform);
        app.MapGet("/api/netwidgets/releases/{platform}",(string platform)=>Find(platform) is {} r ? Results.Json(new {r.Version,r.Payload.Size,r.Payload.Sha256}) : Results.NotFound()).AllowAnonymous();
        app.MapGet("/netwidgets/download/{platform}",async(HttpContext c,string platform,Files files,Store db)=>{
            var r=Find(platform);if(r==null){c.Response.StatusCode=404;return;}
            await db.Audit(c.User.Identity!.Name!,"netwidgets-installer",platform+" "+r.Version);
            await files.Download(c,ObjectKey(r,r.Installer),r.Installer.Filename);
        }).RequireAuthorization();
        app.MapGet("/netwidgets/authorize/{platform}",(HttpContext c,string platform)=>Find(platform) is {} r ?
            Ui.Page(c,"Authorize NetWidgets","<p>Generate a ten-minute installation code for "+Label(platform)+" version "+Ui.E(r.Version)+". Paste it into the NetWidgets installer on your computer.</p>"+Ui.Form(c,"/netwidgets/authorize/"+platform,"<button>Generate installation code</button>"),narrow:true):Results.NotFound()).RequireAuthorization();
        app.MapPost("/netwidgets/authorize/{platform}",(HttpContext c,string platform,IDataProtectionProvider keys)=>{
            var r=Find(platform);if(r==null)return Results.NotFound();
            var token=Codes(keys).Protect($"{Licenses.User(c)}|{platform}|{r.Version}",TimeSpan.FromMinutes(10));
            return Ui.Page(c,"NetWidgets installation code","<p>Copy this code into your installer. It expires in ten minutes.</p><textarea readonly aria-label='Installation code'>"+Ui.E(token)+"</textarea>",narrow:true);
        }).RequireAuthorization().RequireRateLimiting("auth");
        app.MapGet("/api/netwidgets/payload/{platform}/{version}",async(HttpContext c,string platform,string version,IDataProtectionProvider keys,Store db,Files files)=>{
            var r=Find(platform);if(r==null||r.Version!=version){c.Response.StatusCode=404;return;}
            var header=c.Request.Headers.Authorization.ToString();
            if(!header.StartsWith("Bearer ",StringComparison.Ordinal)||header.Length>4096){c.Response.StatusCode=401;return;}
            string[] claims;
            try {claims=Codes(keys).Unprotect(header[7..]).Split('|');}catch(CryptographicException){c.Response.StatusCode=401;return;}
            if(claims.Length!=3||claims[1]!=platform||claims[2]!=version||!Guid.TryParse(claims[0],out var user)){c.Response.StatusCode=403;return;}
            var account=await db.Rows("SELECT email FROM users WHERE id=$1 AND enabled",user);
            if(account.Count!=1){c.Response.StatusCode=403;return;}
            await db.Audit((string)account[0][0],"netwidgets-install",platform+" "+version);
            await files.Download(c,ObjectKey(r,r.Payload),r.Payload.Filename);
        }).AllowAnonymous().RequireRateLimiting("license");
    }
}
