using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using InfinityUrban.Web;

sealed class FakePriceLabsPms:HttpMessageHandler
{
    public const string Token="fake-pms-integration-token-for-tests-only";
    public PmsRemoteConfiguration Configuration=new(null,null,null,null);
    public int Reads,Writes;public bool Fail,FailAfterWrite,IgnoreReadback;
    public Func<string,Task>? VerifyUrl;
    public JsonElement LastWrite;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        if(request.RequestUri!.AbsoluteUri!="https://api.pricelabs.co/v2/integration/api/integration"||request.Headers.GetValues("X-INTEGRATION-NAME").Single()!="infinity_urban"||request.Headers.GetValues("X-INTEGRATION-TOKEN").Single()!=Token)throw new Exception("Unexpected PMS API destination or credentials");
        if(Fail)return new(HttpStatusCode.Unauthorized){Content=JsonContent.Create(new{error="PRIVATE UPSTREAM BODY"})};
        if(request.Method==HttpMethod.Get)
        {
            Reads++;return new(HttpStatusCode.OK){Content=JsonContent.Create(new{integration=new{sync_url=Configuration.SyncUrl,calendar_trigger_url=Configuration.CalendarTriggerUrl,hook_url=Configuration.HookUrl,features=Configuration.Features}})};
        }
        if(request.Method!=HttpMethod.Post)throw new Exception("Unexpected PMS API method");
        Writes++;LastWrite=await request.Content!.ReadFromJsonAsync<JsonElement>(ct);var integration=LastWrite.GetProperty("integration");
        if(integration.GetProperty("regenerate_token").GetBoolean())throw new Exception("Token regeneration must never be enabled");
        if(integration.GetProperty("features").EnumerateObject().Any(p=>p.Value.GetBoolean()))throw new Exception("Unsupported features must not be enabled");
        var sync=integration.GetProperty("sync_url").GetString()!;var calendar=integration.GetProperty("calendar_trigger_url").GetString()!;var hook=integration.GetProperty("hook_url").GetString()!;
        if(VerifyUrl is not null){await VerifyUrl(sync);await VerifyUrl(calendar);await VerifyUrl(hook);}
        if(!IgnoreReadback)Configuration=new(sync,calendar,hook,integration.GetProperty("features").EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.GetBoolean()));
        if(FailAfterWrite)throw new HttpRequestException("Simulated uncertain configuration result");
        return new(HttpStatusCode.OK){Content=JsonContent.Create(new{message="Success",error=(string?)null})};
    }
}
