namespace InfinityUrban.Web;

public static class PricingEndpoints
{
    public static void MapPricing(this WebApplication app)
    {
        app.MapGet("/precificacao",async(HttpContext context)=>{await IntegrationAccess.Operator(context);return Results.File(Path.Combine(app.Environment.ContentRootPath,"Pages","pricing.html"),"text/html");}).RequireAuthorization();
        var api=app.MapGroup("/api/pricing").RequireAuthorization().AddEndpointFilter(async(context,next)=>
        {
            // Preview is a read operation but uses POST to bound its query body. Other writes require admin/master.
            await IntegrationAccess.Operator(context.HttpContext,context.HttpContext.Request.Method!="GET"&&context.HttpContext.Request.Path!="/api/pricing/preview");
            return await next(context);
        });
        api.MapGet("",(PricingService service,HttpContext context)=>service.Workspace(context.RequestAborted));
        api.MapGet("/listings",(PriceLabsClient client,HttpContext context)=>client.Listings(context.RequestAborted));
        api.MapGet("/rooms/{room:guid}/rates",(Guid room,PricingService service,HttpContext context)=>service.Rates(room,context.RequestAborted));
        api.MapPost("/links",async(PricingLinkInput input,PricingService service,HttpContext context)=>await service.Link(input,(await IntegrationAccess.Operator(context,true)).Id,context.RequestAborted));
        api.MapPost("/rooms/{room:guid}/rules",async(Guid room,PricingRulesInput input,PricingService service,HttpContext context)=>await service.Rules(room,input,(await IntegrationAccess.Operator(context,true)).Id));
        api.MapPost("/rooms/{room:guid}/unlink",async(Guid room,PricingRevisionInput input,PricingService service,HttpContext context)=>await service.Remove(room,input,(await IntegrationAccess.Operator(context,true)).Id));
        api.MapPost("/rooms/{room:guid}/request-creation",async(Guid room,PricingRevisionInput input,PricingService service,HttpContext context)=>await service.RequestCreation(room,input,(await IntegrationAccess.Operator(context,true)).Id,context.RequestAborted));
        api.MapPost("/markups",async(PricingMarkupInput input,PricingService service,HttpContext context)=>await service.Markups(input,(await IntegrationAccess.Operator(context,true)).Id));
        api.MapPost("/restore",async(PricingRestoreInput input,PricingService service,HttpContext context)=>await service.Restore(input,(await IntegrationAccess.Operator(context,true)).Id));
        api.MapPost("/preview",(PricingPreviewInput input,PricingService service,HttpContext context)=>service.Preview(input,context.RequestAborted));
    }
}
