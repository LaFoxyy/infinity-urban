using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

namespace InfinityUrban.Web;

public sealed record PriceLabsListing(string Id,string Pms,string Name,string Currency,decimal? Base,decimal? Min,decimal? Max,bool SyncEnabled,PriceLabsChannel[] Channels);
public sealed record PriceLabsChannel(string Channel,string Id);
public sealed record PriceLabsDay(DateOnly Date,decimal Price,int MinStay,bool? CheckIn,bool? CheckOut,decimal? WeeklyDiscount,decimal? MonthlyDiscount,decimal? ExtraPersonFee,int? ExtraPersonTrigger);
public sealed record PriceLabsPrices(string Currency,DateTimeOffset? RefreshedAt,PriceLabsDay[] Days,bool HasLosPricing);

// Deliberately read-only: listing_prices is a documented POST query, not a price push.
// Neither URLs nor credentials can be supplied by the browser. No automatic refresh/sync calls.
public sealed class PriceLabsClient(HttpClient http,IConfiguration configuration)
{
    public bool Configured=>configuration.GetValue<bool>("PriceLabs:Enabled")&&!string.IsNullOrWhiteSpace(configuration["PriceLabs:ApiKey"]);
    private async Task<JsonElement> Query(string path,object? input,CancellationToken ct)
    {
        if(!Configured)throw new PortalError(503,"A consulta ao PriceLabs aguarda a habilitação da API no servidor.");
        using var request=new HttpRequestMessage(input is null?HttpMethod.Get:HttpMethod.Post,"https://api.pricelabs.co/v1/"+path);
        request.Headers.Add("X-API-Key",configuration["PriceLabs:ApiKey"]);
        if(input is not null)request.Content=JsonContent.Create(input);
        using var response=await http.SendAsync(request,ct);
        if(!response.IsSuccessStatusCode)throw new PortalError(response.StatusCode==System.Net.HttpStatusCode.TooManyRequests?429:502,
            "O PriceLabs não confirmou a consulta. Confira a habilitação da API e tente novamente.");
        try{return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(ct));}
        catch(JsonException){throw new PortalError(502,"O PriceLabs retornou dados inválidos.");}
    }
    internal static string? Text(JsonElement item,string key)=>item.ValueKind==JsonValueKind.Object&&item.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
    internal static decimal? Number(JsonElement item,string key)
    {
        if(item.ValueKind!=JsonValueKind.Object||!item.TryGetProperty(key,out var value))return null;
        if(value.ValueKind==JsonValueKind.Number&&value.TryGetDecimal(out var number))return number;
        return value.ValueKind==JsonValueKind.String&&decimal.TryParse(value.GetString(),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out number)?number:null;
    }
    private static bool? Flag(JsonElement item,string key)=>item.TryGetProperty(key,out var value)?value.ValueKind switch{JsonValueKind.True=>true,JsonValueKind.False=>false,_=>null}:null;
    public async Task<PriceLabsListing[]> Listings(CancellationToken ct)
    {
        var root=await Query("listings",null,ct);
        if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("listings",out var listings)||listings.ValueKind!=JsonValueKind.Array)throw new PortalError(502,"O PriceLabs não confirmou a lista de apartamentos.");
        var result=new List<PriceLabsListing>();
        foreach(var row in listings.EnumerateArray())
        {
            var id=Text(row,"id");var pms=Text(row,"pms");var currency=Text(row,"currency");
            if(string.IsNullOrWhiteSpace(id)||id.Length>200||string.IsNullOrWhiteSpace(pms)||pms.Length>100||currency?.Length!=3)
                throw new PortalError(502,"O PriceLabs retornou um apartamento sem identificação ou moeda válida.");
            var channels=row.TryGetProperty("channel_listing_details",out var details)&&details.ValueKind==JsonValueKind.Array
                ?details.EnumerateArray().Select(c=>new PriceLabsChannel(Text(c,"channel_name")??"",Text(c,"channel_listing_id")??"")).Where(c=>c.Channel!=""&&c.Id!="").ToArray():[];
            result.Add(new(id,pms,Text(row,"name")??id,currency.ToUpperInvariant(),Number(row,"base"),Number(row,"min"),Number(row,"max"),Flag(row,"push_enabled")==true,channels));
        }
        if(result.Select(r=>(r.Pms,r.Id)).Distinct().Count()!=result.Count)throw new PortalError(502,"O PriceLabs retornou identificadores repetidos.");
        return result.ToArray();
    }
    public async Task<PriceLabsPrices> Prices(string id,string pms,DateOnly from,DateOnly to,CancellationToken ct)
    {
        var root=await Query("listing_prices",new{listings=new[]{new{id,pms,dateFrom=from.ToString("yyyy-MM-dd"),dateTo=to.ToString("yyyy-MM-dd"),reason=false}}},ct);
        if(root.ValueKind!=JsonValueKind.Array||root.GetArrayLength()!=1)throw new PortalError(502,"O PriceLabs não confirmou as tarifas do apartamento.");
        var row=root[0];
        if(row.ValueKind!=JsonValueKind.Object||Text(row,"id")!=id||Text(row,"pms")!=pms||row.TryGetProperty("error",out _)||row.TryGetProperty("error_status",out _))
            throw new PortalError(409,"As tarifas deste vínculo estão indisponíveis no PriceLabs. Confira o anúncio e a sincronização.");
        if(!row.TryGetProperty("data",out var data)||data.ValueKind!=JsonValueKind.Array)throw new PortalError(502,"O PriceLabs não retornou o calendário de preços.");
        var days=new List<PriceLabsDay>();
        foreach(var day in data.EnumerateArray())
        {
            if(!DateOnly.TryParseExact(Text(day,"date"),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)||date<from||date>to)
                throw new PortalError(502,"O PriceLabs retornou uma data fora do período solicitado.");
            var price=Number(day,"price");var stay=Number(day,"min_stay");
            if(price is null or <=0 or >10000000||stay is null or <1 or >730||decimal.Truncate(stay.Value)!=stay)
                throw new PortalError(502,"O PriceLabs retornou uma diária ou estadia mínima inválida.");
            days.Add(new(date,price.Value,(int)stay.Value,Flag(day,"check_in"),Flag(day,"check_out"),Number(day,"weekly_discount"),Number(day,"monthly_discount"),Number(day,"extra_person_fee"),(int?)Number(day,"extra_person_fee_trigger")));
        }
        if(days.Count!=to.DayNumber-from.DayNumber+1||days.Select(d=>d.Date).Distinct().Count()!=days.Count)
            throw new PortalError(409,"O calendário do PriceLabs está incompleto ou contém datas repetidas. Nenhuma tarifa foi enviada.");
        var refreshed=DateTimeOffset.TryParse(Text(row,"last_refreshed_at"),CultureInfo.InvariantCulture,DateTimeStyles.None,out var timestamp)?timestamp:(DateTimeOffset?)null;
        return new(Text(row,"currency")??"",refreshed,days.OrderBy(d=>d.Date).ToArray(),row.TryGetProperty("los_pricing",out var los)&&los.ValueKind==JsonValueKind.Object&&los.EnumerateObject().Any());
    }
}
