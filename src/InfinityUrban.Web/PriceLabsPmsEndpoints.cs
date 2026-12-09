namespace InfinityUrban.Web;

public static class PriceLabsPmsEndpoints
{
    private static async Task<bool> PublicHttps(HttpContext context,PriceLabsPmsConnection connection)
    {
        var state=await connection.State();return context.Request.IsHttps&&context.Request.Host.Value==new Uri(state.PublicOrigin).Authority;
    }
    public static void MapPriceLabsPms(this WebApplication app)
    {
        app.MapGet("/integracao-pricelabs",async(HttpContext context)=>{await IntegrationAccess.Operator(context,true);return Results.File(Path.Combine(app.Environment.ContentRootPath,"Pages","pricelabs-pms.html"),"text/html");}).RequireAuthorization();
        var api=app.MapGroup("/api/pricelabs-pms/admin").RequireAuthorization().AddEndpointFilter(async(context,next)=>{await IntegrationAccess.Operator(context.HttpContext,true);return await next(context);});
        api.MapGet("",async(PriceLabsPmsConnection connection,PriceLabsPmsInbox inbox,HttpContext context)=>new{connection=await connection.View(await PublicHttps(context,connection)),receipts=await inbox.Recent(context.RequestAborted),fetchedAt=DateTimeOffset.UtcNow});
        api.MapPost("/connection",async(PmsConnectionInput input,PriceLabsPmsConnection connection,HttpContext context)=>{await connection.Save(input);return await connection.View(await PublicHttps(context,connection));});
        api.MapGet("/remote",async(PriceLabsPmsConnection connection,PriceLabsPmsClient client,HttpContext context)=>await client.Inspect(await connection.State(),context.RequestAborted));
        api.MapPost("/register",async(PmsRegistrationInput input,PriceLabsPmsRegistration registration,PriceLabsPmsConnection connection,HttpContext context)=>await registration.Register(input,await PublicHttps(context,connection),context.RequestAborted));
        foreach(var kind in new[]{"sync","calendar","hook"})
        {
            var endpointKind=kind;
            app.MapPost("/api/pricelabs-pms/callbacks/"+kind,(PriceLabsPmsCallbacks callbacks,HttpContext context)=>callbacks.Receive(endpointKind,context))
                .AllowAnonymous().RequireRateLimiting("pricelabs-pms");
        }
    }
}
