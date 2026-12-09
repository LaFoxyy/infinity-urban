using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InfinityUrban.Web;
using Microsoft.Extensions.DependencyInjection;

static class PriceLabsPmsChecks
{
    private static HttpRequestMessage Signed(string kind,string body,string? id=null,string? timestamp=null)
    {
        id??=Guid.NewGuid().ToString("D");timestamp??=DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();const string source="pricelabs";
        string Sign(string value)=>Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(FakePriceLabsPms.Token),Encoding.UTF8.GetBytes(value)));
        var signed="v1."+Sign($"v1:{source}:{timestamp}:{id}");
        var request=new HttpRequestMessage(HttpMethod.Post,"/api/pricelabs-pms/callbacks/"+kind){Content=new StringContent(body,Encoding.UTF8,"application/json")};
        foreach(var pair in new Dictionary<string,string>{{"X-SOURCE",source},{"X-PL-TIMESTAMP",timestamp},{"X-PL-REQUESTID",id},{"X-PL-SIGNED-HEADERS",signed},{"X-PL-SIGNED-BODY",Sign(signed+body)}})request.Headers.Add(pair.Key,pair.Value);
        return request;
    }
    public static async Task Run(IServiceProvider services,HttpClient client,FakeSupabase auth,UnifiedTransport channex,FakePriceLabsPms remote,Action<bool,string> check,Func<Task<string>> csrfToken,Func<string,object,string?,Task<HttpResponseMessage>> post)
    {
        using var external = new HttpClient(new HttpClientHandler{UseCookies=false}){BaseAddress=client.BaseAddress};
        auth.CurrentRole="master";var csrf=await csrfToken();var writes=channex.Writes.Count;
        async Task<JsonElement> Read(string path){using var response=await client.GetAsync(path);response.EnsureSuccessStatusCode();return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());}
        async Task<JsonElement> Submit(string path,object input){using var response=await post(path,input,csrf);if(!response.IsSuccessStatusCode)throw new Exception(path+": "+await response.Content.ReadAsStringAsync());return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());}
        check((await client.GetAsync("/integracao-pricelabs")).IsSuccessStatusCode,"Admin can open the temporary PMS integration workspace");
        check((await external.PostAsJsonAsync("/api/pricelabs-pms/callbacks/hook",new{verify=true})).StatusCode==HttpStatusCode.ServiceUnavailable,"Callbacks remain disabled before credentials are enabled");
        var initial=(await Read("/api/pricelabs-pms/admin")).GetProperty("connection");
        var input=new PmsConnectionInput(initial.GetProperty("revision").GetString()!,true,"infinity_urban",FakePriceLabsPms.Token,"https://app.urbaninfinity.com.br");
        check((await post("/api/pricelabs-pms/admin/connection",input,null)).StatusCode==HttpStatusCode.BadRequest,"Admin credential changes require CSRF");
        check((await post("/api/pricelabs-pms/admin/connection",input with{PublicOrigin="https://other-client.invalid"},csrf)).StatusCode==HttpStatusCode.BadRequest,"Callback origins cannot target unrelated hosts");
        var saved=await Submit("/api/pricelabs-pms/admin/connection",input);
        check(saved.GetProperty("configured").GetBoolean()&&!saved.GetRawText().Contains(FakePriceLabsPms.Token)&&remote.Reads==0&&remote.Writes==0,"Saving protected credentials does not contact PriceLabs or return the token");
        var files=services.GetRequiredService<CatalogFiles>();var file=await files.Load<PmsConnectionState>("pricelabs-pms-connection-v1");
        check(file?.ProtectedToken is not null&&!JsonSerializer.Serialize(file).Contains(FakePriceLabsPms.Token),"PMS token is persisted only through Data Protection");
        var config=await Read("/api/pricelabs-pms/admin/remote");check(config.GetProperty("syncUrl").ValueKind==JsonValueKind.Null,"GET integration reports the actual unconfigured remote state");
        remote.Fail=true;
        using(var failure=await client.GetAsync("/api/pricelabs-pms/admin/remote")){var body=await failure.Content.ReadAsStringAsync();check(failure.StatusCode==HttpStatusCode.BadGateway&&!body.Contains("PRIVATE")&&!body.Contains(FakePriceLabsPms.Token),"PMS API failures never expose provider response bodies or tokens");}
        remote.Fail=false;
        var register=new PmsRegistrationInput(saved.GetProperty("revision").GetString()!,config.GetProperty("revision").GetString()!,true);
        check((await post("/api/pricelabs-pms/admin/register",register,csrf)).StatusCode==HttpStatusCode.Conflict&&remote.Writes==0,"Local HTTP preview cannot register public callbacks");
        check((await external.PostAsJsonAsync("/api/pricelabs-pms/callbacks/hook",new{verify=true})).StatusCode==HttpStatusCode.Forbidden,"Unsigned verification is rejected outside an explicit registration window");
        check((await external.PostAsJsonAsync("/api/pricelabs-pms/callbacks/sync",new{verify=true,listing_id="injected"})).StatusCode==HttpStatusCode.Unauthorized,"Verification bypass accepts no extra fields or processing payload");
        const string docToken="26eea40c-f297-4b68-aeb8-bb626fe4b5e5";
        check(PriceLabsPmsSignature.Verify(docToken,"request_source","request_timestamp","request_id","v1.567425e5a91b576652d591cabea78e9e1fe017d1c67e2d812ae2859c355965ff","24eb5b10076b8efb19c63d2bc128c190694b2b26290e830c33c819592cfc7480",Encoding.UTF8.GetBytes("{\"test\":\"body\"}")),"HMAC headers match the official reference and body authentication matches independently verified exact bytes");
        using(var unsigned=await external.PostAsJsonAsync("/api/pricelabs-pms/callbacks/hook",new{message="untrusted"}))check(unsigned.StatusCode==HttpStatusCode.Unauthorized,"Unsigned operational callbacks cannot bypass cookie or CSRF authentication");
        const string hook="{\"_json\":{\"API_FAILED_SYNC\":\"listing-1\"}}";
        var requestId=Guid.NewGuid().ToString("D");
        using(var signed=Signed("hook",hook,requestId))check((await external.SendAsync(signed)).IsSuccessStatusCode,"An authenticated external notification is durably received without a portal cookie token");
        using(var repeated=Signed("hook",hook,requestId))check((await external.SendAsync(repeated)).IsSuccessStatusCode,"Identical authenticated notification retries are idempotent");
        using(var changed=Signed("hook","{\"other\":true}",requestId))check((await external.SendAsync(changed)).StatusCode==HttpStatusCode.Conflict,"A reused callback ID with another body is rejected");
        using(var modified=Signed("hook",hook)){modified.Content=new StringContent(hook+" ",Encoding.UTF8,"application/json");check((await external.SendAsync(modified)).StatusCode==HttpStatusCode.Unauthorized,"Body signatures cover exact bytes, including whitespace");}
        using(var old=Signed("hook",hook,timestamp:DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds().ToString()))check((await external.SendAsync(old)).StatusCode==HttpStatusCode.Unauthorized,"Old signed requests are rejected by the replay time window");
        using(var oversized=Signed("hook","{\"x\":\""+new string('a',PriceLabsPmsCallbacks.BodyLimit)+"\"}"))check((await external.SendAsync(oversized)).StatusCode==HttpStatusCode.RequestEntityTooLarge,"Callback bodies have a bounded size");
        const string prices="{\"listing_id\":\"listing-1\",\"data\":[{\"date\":\"2027-01-01\",\"price\":100,\"min_stay\":2}]}";
        using(var sync=Signed("sync",prices)){using var result=await external.SendAsync(sync);var text=await result.Content.ReadAsStringAsync();check(result.StatusCode==HttpStatusCode.ServiceUnavailable&&text.Contains("\"applied\":false"),"Staged prices are never falsely acknowledged as successfully applied");}
        using(var calendar=Signed("calendar","{\"listing_id\":\"listing-1\",\"start_date\":\"2027-01-01\",\"end_date\":\"2027-01-03\"}"))check((await external.SendAsync(calendar)).StatusCode==HttpStatusCode.ServiceUnavailable,"Calendar requests remain pending until a real calendar publisher exists");
        using(var bad=Signed("sync","{\"listing_id\":\"listing-1\",\"data\":[{\"date\":\"2027-01-01\",\"price\":0}]}"))check((await external.SendAsync(bad)).StatusCode==HttpStatusCode.BadRequest,"Invalid rates are refused even with a valid signature");
        var receipts=(await Read("/api/pricelabs-pms/admin")).GetProperty("receipts");
        check(receipts.GetArrayLength()==3&&receipts.EnumerateArray().Count(r=>r.GetProperty("outcome").GetString()=="pending_processing")==2&&!receipts.GetRawText().Contains("API_FAILED_SYNC"),"Admin receipts show redacted status metadata and deduplicate notifications");
        using var scope=services.CreateScope();var registration=scope.ServiceProvider.GetRequiredService<PriceLabsPmsRegistration>();var connection=services.GetRequiredService<PriceLabsPmsConnection>();
        remote.VerifyUrl=async url=>{using var response=await external.PostAsJsonAsync(new Uri(url).AbsolutePath,new{verify=true});if(!response.IsSuccessStatusCode)throw new Exception("Provider URL verification failed");};
        var state=await connection.State();
        await registration.Register(new(state.Revision,remote.Configuration.Revision,true),true,default);
        state=await connection.State();
        check(remote.Writes==1&&state.Registration=="confirmed"&&state.ProbeUntil is null&&state.AttemptUntil is null,"Registration enables a narrow URL probe window and confirms remote readback before closing it");
        check(!remote.LastWrite.GetProperty("integration").GetProperty("regenerate_token").GetBoolean()&&remote.Configuration.Features!.Values.All(v=>!v),"URL registration keeps the token and all unsupported features unchanged or disabled");
        var after=(await Read("/api/pricelabs-pms/admin")).GetProperty("connection");
        check(!after.GetProperty("productionProcessingEnabled").GetBoolean()&&!after.GetRawText().Contains(FakePriceLabsPms.Token),"Confirmed URL registration does not enable price processing or disclose credentials");
        state=await connection.State();remote.Configuration=new(null,null,null,null);remote.IgnoreReadback=true;
        try{await registration.Register(new(state.Revision,remote.Configuration.Revision,true),true,default);throw new Exception("Missing readback accepted");}catch(PortalError e){state=await connection.State();check(e.Status==409&&state.Registration=="uncertain","HTTP success without confirmed URL readback never becomes a successful registration");}remote.IgnoreReadback=false;
        remote.Configuration=new("https://another-pms.invalid/sync",null,null,null);var before=remote.Writes;
        try{await registration.Register(new(state.Revision,remote.Configuration.Revision,true),true,default);throw new Exception("Existing integration overwritten");}catch(PortalError e){check(e.Status==409&&remote.Writes==before,"Existing external URLs cannot be overwritten by the setup workspace");}
        state=await connection.State();remote.Configuration=new(null,null,null,new(){{"min_stay",true}});
        try{await registration.Register(new(state.Revision,remote.Configuration.Revision,true),true,default);throw new Exception("Active features overwritten");}catch(PortalError e){check(e.Status==409&&remote.Writes==before,"Active remote pricing features are protected from accidental reset");}
        state=await connection.State();remote.Configuration=new(null,null,null,null);remote.FailAfterWrite=true;
        try{await registration.Register(new(state.Revision,remote.Configuration.Revision,true),true,default);throw new Exception("Lost response ignored");}catch(HttpRequestException){state=await connection.State();check(state.Registration=="uncertain"&&state.ProbeUntil is null&&state.AttemptUntil is null,"A lost registration response remains uncertain and closes the probe window");}remote.FailAfterWrite=false;
        foreach(var role in new[]{"funcionario","proprietario"})
        {
            auth.CurrentRole=role;var reads=remote.Reads;
            check((await client.GetAsync("/integracao-pricelabs")).StatusCode==HttpStatusCode.Forbidden&&(await client.GetAsync("/api/pricelabs-pms/admin")).StatusCode==HttpStatusCode.Forbidden&&(await client.GetAsync("/api/pricelabs-pms/admin/remote")).StatusCode==HttpStatusCode.Forbidden&&(await post("/api/pricelabs-pms/admin/connection",input,csrf)).StatusCode==HttpStatusCode.Forbidden&&remote.Reads==reads,"Only admin/master can access PMS setup or credentials: "+role);
        }
        auth.CurrentRole="master";
        check((await external.GetAsync("/api/pricelabs-pms/admin")).StatusCode==HttpStatusCode.Unauthorized,"Unauthenticated callers cannot access the integration workspace");
        check(channex.Writes.Count==writes,"PMS callback setup and staged receipts make zero Channex writes");
    }
}
