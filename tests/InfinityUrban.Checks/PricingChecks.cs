using System.Net;
using System.Text.Json;
using InfinityUrban.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

static class PricingChecks
{
    public static async Task Run(IServiceProvider services,HttpClient client,FakeSupabase auth,UnifiedTransport remote,FakePriceLabs pl,Action<bool,string> check,Func<Task<string>> token,Func<string,object,string?,Task<HttpResponseMessage>> post)
    {
        auth.CurrentRole="master";remote.SeedPricingRates();var beforeWrites=remote.Writes.Count;var csrf=await token();
        var configuration=services.GetRequiredService<IConfiguration>();
        using(var scope=services.CreateScope())
        {
            var priceLabs=scope.ServiceProvider.GetRequiredService<PriceLabsClient>();
            configuration["PriceLabs:Enabled"]="false";var count=pl.Calls;
            try{await priceLabs.Listings(default);throw new Exception("Disabled PriceLabs accepted a query");}catch(PortalError error){check(error.Status==503&&pl.Calls==count,"Disabled PriceLabs never opens an external connection");}
            configuration["PriceLabs:Enabled"]="true";
        }
        check((await client.GetAsync("/precificacao")).IsSuccessStatusCode,"Pricing workspace is available to approved operators");
        async Task<JsonElement> Get(string path){using var response=await client.GetAsync(path);response.EnsureSuccessStatusCode();return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());}
        async Task<JsonElement> Mutate(string path,object body){using var response=await post(path,body,csrf);if(!response.IsSuccessStatusCode)throw new Exception(path+": "+await response.Content.ReadAsStringAsync());return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());}
        var workspace=await Get("/api/pricing");var initial=workspace.GetProperty("state");var revision=initial.GetProperty("revision").GetString()!;
        check(workspace.GetProperty("mode").GetString()=="preview"&&!workspace.GetProperty("externalWritesEnabled").GetBoolean()&&!workspace.GetProperty("partnerOnboardingAvailable").GetBoolean(),"Pricing workspace cannot activate production writes or claim partner onboarding");
        check(initial.GetProperty("airbnbMarkup").GetDecimal()==10&&initial.GetProperty("bookingMarkup").GetDecimal()==20,"Account markup defaults reproduce Airbnb +10% and Booking +20%");
        var listings=await Get("/api/pricing/listings");
        check(listings.GetArrayLength()==2&&!listings.GetRawText().Contains("secret")&&!listings.GetRawText().Contains("fake-key"),"Listing response exposes an allowlist and preserves ID + provider identities");
        var room=Guid.Parse(UnifiedTransport.ExistingRoom);var sibling=Guid.Parse(UnifiedTransport.SiblingRoom);
        var link=new PricingLinkInput(revision,room,UnifiedTransport.PricingRate,"existing-airbnb","airbnb",true);
        check((await post("/api/pricing/links",link,null)).StatusCode==HttpStatusCode.BadRequest,"Pricing draft mutations require CSRF");
        check((await post("/api/pricing/links",link with{RatePlanId=UnifiedTransport.OtherPricingRate},csrf)).StatusCode==HttpStatusCode.Conflict,"Pricing cannot attach a sibling apartment tariff");
        check((await post("/api/pricing/links",link with{ListingId="not-in-account"},csrf)).StatusCode==HttpStatusCode.BadRequest,"Arbitrary PriceLabs IDs cannot be linked without account validation");
        pl.WrongListingCurrency=true;
        check((await post("/api/pricing/links",link,csrf)).StatusCode==HttpStatusCode.Conflict,"A currency mismatch is rejected when linking");pl.WrongListingCurrency=false;
        var saved=await Mutate("/api/pricing/links",link);revision=saved.GetProperty("revision").GetString()!;
        var repeated=await Mutate("/api/pricing/links",link with{Revision=revision});
        check(repeated.GetProperty("revision").GetString()==revision&&repeated.GetProperty("links").GetArrayLength()==1,"Retrying the same confirmed draft link is idempotent");
        check((await post("/api/pricing/links",link with{Revision=revision,RoomId=sibling,RatePlanId=UnifiedTransport.OtherPricingRate},csrf)).StatusCode==HttpStatusCode.Conflict,"A PriceLabs provider/listing pair cannot be assigned to two apartments");
        check((await post("/api/pricing/markups",new PricingMarkupInput("initial",11,20),csrf)).StatusCode==HttpStatusCode.Conflict,"Stale pricing revisions cannot overwrite another administrator's work");
        check((await post($"/api/pricing/rooms/{room}/rules",new PricingRulesInput(revision,new(50,100,200,2)),csrf)).StatusCode==HttpStatusCode.BadRequest,"Invalid min/base/max pricing rules are rejected");
        var rules=await Mutate($"/api/pricing/rooms/{room}/rules",new PricingRulesInput(revision,new(200,100,500,3)));revision=rules.GetProperty("revision").GetString()!;
        check(rules.GetProperty("links")[0].GetProperty("draftRules").GetProperty("minStay").GetInt32()==3,"Business rules are stored as drafts without touching PriceLabs");
        var from=new DateOnly(2027,1,1);var previewInput=new PricingPreviewInput(room,from,from.AddDays(1));
        var preview=await Mutate("/api/pricing/preview",previewInput);var day=preview.GetProperty("days")[0];
        check(day.GetProperty("source").GetDecimal()==100.05m&&day.GetProperty("airbnb").GetDecimal()==110.06m&&day.GetProperty("booking").GetDecimal()==120.06m,"Channel markup uses decimal rounding and only the accommodation price");
        check(day.GetProperty("minStay").GetInt32()==2&&day.GetProperty("extraPersonFee").GetDecimal()==50&&!day.GetProperty("checkOut").GetBoolean(),"PriceLabs rules and extra fees remain distinct; local draft restrictions do not overwrite source data");
        check(!preview.GetProperty("externalWritesEnabled").GetBoolean()&&preview.GetProperty("warnings").GetArrayLength()>=5,"Preview exposes migration, LOS and local-rule warnings without sending prices");
        check((await post("/api/pricing/preview",previewInput with{To=from.AddDays(90)},csrf)).StatusCode==HttpStatusCode.BadRequest,"Pricing queries are limited to ninety days");
        pl.MissingDate=true;check((await post("/api/pricing/preview",previewInput,csrf)).StatusCode==HttpStatusCode.Conflict,"Incomplete calendars do not produce a successful preview");pl.MissingDate=false;
        pl.DuplicateDate=true;check((await post("/api/pricing/preview",previewInput,csrf)).StatusCode==HttpStatusCode.Conflict,"Repeated calendar dates do not produce a successful preview");pl.DuplicateDate=false;
        pl.WrongIdentity=true;check((await post("/api/pricing/preview",previewInput,csrf)).StatusCode==HttpStatusCode.Conflict,"A response for another apartment is never accepted");pl.WrongIdentity=false;
        pl.WrongCurrency=true;check((await post("/api/pricing/preview",previewInput,csrf)).StatusCode==HttpStatusCode.Conflict,"A preview refuses currency changes instead of converting money silently");pl.WrongCurrency=false;
        pl.Fail=true;using(var failed=await client.GetAsync("/api/pricing/listings")){var body=await failed.Content.ReadAsStringAsync();check(failed.StatusCode==HttpStatusCode.BadGateway&&!body.Contains("SECRET")&&!body.Contains("fake-key"),"Provider failures do not leak raw error bodies or credentials");}pl.Fail=false;
        var margins=await Mutate("/api/pricing/markups",new PricingMarkupInput(revision,12,21));revision=margins.GetProperty("revision").GetString()!;
        var checkpoint=margins.GetProperty("history").EnumerateArray().Last().GetProperty("id").GetGuid();
        var restored=await Mutate("/api/pricing/restore",new PricingRestoreInput(revision,checkpoint));revision=restored.GetProperty("revision").GetString()!;
        check(restored.GetProperty("airbnbMarkup").GetDecimal()==10&&restored.GetProperty("bookingMarkup").GetDecimal()==20&&restored.GetProperty("history").EnumerateArray().Last().GetProperty("action").GetString()=="restore","Local rollback restores the before-image and records its own audit event");
        var queued=await Mutate($"/api/pricing/rooms/{sibling}/request-creation",new PricingRevisionInput(revision));revision=queued.GetProperty("revision").GetString()!;
        var queuedAgain=await Mutate($"/api/pricing/rooms/{sibling}/request-creation",new PricingRevisionInput(revision));
        check(queuedAgain.GetProperty("onboarding").GetArrayLength()==1&&queuedAgain.GetProperty("revision").GetString()==revision,"Creating a new PriceLabs apartment remains a deduplicated pending request until partner access is granted");
        auth.CurrentRole="funcionario";
        check((await client.GetAsync("/api/pricing")).IsSuccessStatusCode&&(await post("/api/pricing/preview",previewInput,csrf)).IsSuccessStatusCode&&(await post("/api/pricing/markups",new PricingMarkupInput(revision,1,2),csrf)).StatusCode==HttpStatusCode.Forbidden,"Staff can consult pricing but cannot alter configuration");
        auth.CurrentRole="proprietario";var calls=pl.Calls;
        check((await client.GetAsync("/api/pricing")).StatusCode==HttpStatusCode.Forbidden&&(await client.GetAsync("/api/pricing/listings")).StatusCode==HttpStatusCode.Forbidden&&(await post("/api/pricing/preview",previewInput,csrf)).StatusCode==HttpStatusCode.Forbidden&&pl.Calls==calls,"Owners cannot retrieve account-wide PriceLabs information or trigger pricing queries");
        auth.CurrentRole="master";
        check(remote.Writes.Count==beforeWrites,"Pricing linking, rules, markups, onboarding and rollback made zero Channex writes");
        remote.ClearPricingRates();
    }
}
