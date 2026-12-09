using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

sealed class FakePriceLabs:HttpMessageHandler
{
    public int Calls;public bool Fail,MissingDate,DuplicateDate,WrongCurrency,WrongIdentity,WrongListingCurrency;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        Calls++;
        if(request.RequestUri!.Host!="api.pricelabs.co"||request.Headers.GetValues("X-API-Key").Single()!="pricelabs-fake-key")throw new Exception("PriceLabs transport escaped its host/key boundary");
        if(Fail)return new(HttpStatusCode.Unauthorized){Content=JsonContent.Create(new{error="SECRET UPSTREAM BODY MUST NOT REACH BROWSER"})};
        if(request.RequestUri.AbsolutePath=="/v1/listings"&&request.Method==HttpMethod.Get)return Ok(new{listings=new object[]{
            new{id="existing-airbnb",pms="airbnb",name="Existing PriceLabs apartment",currency=WrongListingCurrency?"USD":"BRL",@base=200,min=100,max=500,push_enabled=true,channel_listing_details=new[]{new{channel_name="airbnb",channel_listing_id="111111"}},secret="DO NOT EXPOSE ACCOUNT PAYLOAD"},
            new{id="existing-airbnb",pms="guesty",name="Same id, different provider",currency="BRL",@base=200,min=100,max=500,push_enabled=false,channel_listing_details=Array.Empty<object>(),secret="DO NOT EXPOSE ACCOUNT PAYLOAD"}}});
        if(request.RequestUri.AbsolutePath!="/v1/listing_prices"||request.Method!=HttpMethod.Post)throw new Exception("An external PriceLabs write was attempted");
        var root=await request.Content!.ReadFromJsonAsync<JsonElement>(ct);var listing=root.GetProperty("listings")[0];
        var from=DateOnly.Parse(listing.GetProperty("dateFrom").GetString()!);var to=DateOnly.Parse(listing.GetProperty("dateTo").GetString()!);
        var days=Enumerable.Range(0,to.DayNumber-from.DayNumber+1).Select(i=>(object)new{date=from.AddDays(i).ToString("yyyy-MM-dd"),price=100.05m,min_stay=2,check_in=true,check_out=false,weekly_discount=.9m,monthly_discount=.8m,extra_person_fee=50,extra_person_fee_trigger=2}).ToList();
        if(MissingDate)days.RemoveAt(0);if(DuplicateDate)days[0]=days[^1];
        return Ok(new[]{new{id=WrongIdentity?"WRONG APARTMENT":listing.GetProperty("id").GetString(),pms=listing.GetProperty("pms").GetString(),currency=WrongCurrency?"USD":"BRL",last_refreshed_at=DateTimeOffset.UtcNow.ToString("O"),data=days,los_pricing=new Dictionary<string,object>{{"7",new{los_adjustment="-10"}}}}});
    }
    private static HttpResponseMessage Ok(object body)=>new(HttpStatusCode.OK){Content=JsonContent.Create(body)};
}

sealed partial class UnifiedTransport
{
    public static readonly Guid PricingRate=Guid.NewGuid(),OtherPricingRate=Guid.NewGuid();
    public void SeedPricingRates()
    {
        Store("rate_plans",PricingRate.ToString(),new{title="Pricing validation tariff",property_id=ExistingProperty,room_type_id=ExistingRoom,sell_mode="per_room",rate_mode="manual",options=new[]{new{is_primary=true,rate="200.00"}}});
        Store("rate_plans",OtherPricingRate.ToString(),new{title="Sibling tariff",property_id=ExistingProperty,room_type_id=SiblingRoom,sell_mode="per_room",rate_mode="manual",options=new[]{new{is_primary=true,rate="200.00"}}});
    }
    public void ClearPricingRates(){entities.Remove("rate_plans/"+PricingRate);entities.Remove("rate_plans/"+OtherPricingRate);}
}
