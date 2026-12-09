using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace InfinityUrban.Web;

public sealed record PmsRemoteConfiguration(string? SyncUrl,string? CalendarTriggerUrl,string? HookUrl,Dictionary<string,bool>? Features)
{
    public string Revision=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{SyncUrl,CalendarTriggerUrl,HookUrl,features=Features?.OrderBy(p=>p.Key).ToArray()})));
}
public sealed class PmsConnectionState
{
    public string Revision{get;set;}="initial";
    public bool Enabled{get;set;}
    public string IntegrationName{get;set;}="infinity_urban";
    public string? ProtectedToken{get;set;}
    public string PublicOrigin{get;set;}="https://app.urbaninfinity.com.br";
    public DateTimeOffset? ProbeUntil{get;set;}
    public DateTimeOffset? AttemptUntil{get;set;}
    public string Registration{get;set;}="not_registered";
    public PmsRemoteConfiguration? PreviousRemote{get;set;}
    public DateTimeOffset? RegisteredAt{get;set;}
}
public sealed record PmsConnectionInput(string Revision,bool Enabled,string IntegrationName,string? Token,string PublicOrigin);
public sealed record PmsRegistrationInput(string Revision,string RemoteRevision,bool Confirm);
public sealed record PmsConnectionCredentials(string Name,string Token);

public sealed class PriceLabsPmsConnection(CatalogFiles files,IDataProtectionProvider protection,IConfiguration configuration)
{
    private readonly IDataProtector protector=protection.CreateProtector("infinity-urban.pricelabs-pms.credentials.v1");
    private const string Store="pricelabs-pms-connection-v1";
    internal static readonly Guid LockId=new("d9fa9948-356c-44d3-8bf0-9f33791178ba");
    public Task<PmsConnectionState?> Read()=>files.Load<PmsConnectionState>(Store);
    public async Task<PmsConnectionState> State()=>await Read()??new();
    internal Task Persist(PmsConnectionState state){state.Revision=Guid.NewGuid().ToString("N");return files.Save(Store,state);}
    public PmsConnectionCredentials? Credentials(PmsConnectionState state)
    {
        if(!state.Enabled)return null;
        var token=string.IsNullOrEmpty(state.ProtectedToken)?configuration["PriceLabsPms:IntegrationToken"]:Unprotect(state.ProtectedToken);
        return string.IsNullOrWhiteSpace(token)?null:new(state.IntegrationName,token);
    }
    private string Unprotect(string value)
    {
        try{return protector.Unprotect(value);}catch(CryptographicException){throw new PortalError(503,"Não foi possível abrir a credencial protegida. Cadastre o token novamente nesta instalação.");}
    }
    public static bool ValidOrigin(string value)=>value is "https://app.urbaninfinity.com.br" or "https://infinityboard.urbaninfinity.com.br";
    public async Task Save(PmsConnectionInput input)
    {
        if(!ValidOrigin(input.PublicOrigin)||input.IntegrationName!="infinity_urban"||input.Token is {Length:>0} token&&(token.Length is <16 or >512||token.Any(char.IsWhiteSpace)||token.Any(char.IsControl)))
            throw new PortalError(400,"Confira o nome da integração, o token e o endereço público do PMS.");
        using var gate=files.Lock(LockId);var state=await State();
        if(state.Revision!=input.Revision)throw new PortalError(409,"A conexão foi alterada. Atualize antes de salvar.");
        if(state.AttemptUntil>DateTimeOffset.UtcNow)throw new PortalError(409,"Há um cadastro de URLs em andamento. Aguarde a conclusão.");
        state.Enabled=input.Enabled;state.IntegrationName=input.IntegrationName;state.PublicOrigin=input.PublicOrigin;
        if(!string.IsNullOrEmpty(input.Token))state.ProtectedToken=protector.Protect(input.Token);
        state.ProbeUntil=null;await Persist(state);
    }
    public async Task<object> View(bool publicHttps)
    {
        var state=await State();PmsConnectionCredentials? credentials=null;
        try{credentials=Credentials(state);}catch(PortalError){}
        return new{state.Revision,state.Enabled,state.IntegrationName,state.PublicOrigin,configured=credentials is not null,
            registrationEligible=credentials is not null&&publicHttps,productionProcessingEnabled=false,callbacks=CallbackUrls(state),
            state.Registration,state.RegisteredAt,previousRemote=state.PreviousRemote,features=DisabledFeatures()};
    }
    public static Dictionary<string,string> CallbackUrls(PmsConnectionState state)=>new()
    {
        ["sync_url"]=state.PublicOrigin+"/api/pricelabs-pms/callbacks/sync",
        ["calendar_trigger_url"]=state.PublicOrigin+"/api/pricelabs-pms/callbacks/calendar",
        ["hook_url"]=state.PublicOrigin+"/api/pricelabs-pms/callbacks/hook"
    };
    public static Dictionary<string,bool> DisabledFeatures()=>new(){["min_stay"]=false,["check_in"]=false,["check_out"]=false,["monthly_weekly_discounts"]=false,["extra_person_fee"]=false,["los_pricing"]=false,["delta_only"]=false};
}

public sealed class PriceLabsPmsClient(HttpClient http,PriceLabsPmsConnection connection)
{
    private async Task<JsonElement> Send(HttpMethod method,PmsConnectionState state,object? body,CancellationToken ct)
    {
        var credentials=connection.Credentials(state)??throw new PortalError(503,"Cadastre e habilite as credenciais da integração PMS.");
        using var request=new HttpRequestMessage(method,"https://api.pricelabs.co/v2/integration/api/integration");
        request.Headers.Add("X-INTEGRATION-NAME",credentials.Name);request.Headers.Add("X-INTEGRATION-TOKEN",credentials.Token);
        if(body is not null)request.Content=JsonContent.Create(body);
        using var response=await http.SendAsync(request,ct);
        if(!response.IsSuccessStatusCode)throw new PortalError(response.StatusCode==System.Net.HttpStatusCode.TooManyRequests?429:502,"O PriceLabs não confirmou a operação. Confira a conexão antes de repetir.");
        try
        {
            var root=JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(ct));
            if(root.ValueKind!=JsonValueKind.Object||root.TryGetProperty("error",out var error)&&error.ValueKind is not(JsonValueKind.Null or JsonValueKind.False)&&error.ToString()!="")throw new JsonException();
            return root;
        }
        catch(JsonException){throw new PortalError(502,"O PriceLabs não confirmou a configuração da integração.");}
    }
    public async Task<PmsRemoteConfiguration> Inspect(PmsConnectionState state,CancellationToken ct)
    {
        var root=await Send(HttpMethod.Get,state,null,ct);
        if(!root.TryGetProperty("integration",out var data)||data.ValueKind!=JsonValueKind.Object)throw new PortalError(502,"O PriceLabs não retornou os detalhes da integração PMS.");
        string? Url(string key)
        {
            if(!data.TryGetProperty(key,out var value)||value.ValueKind is not(JsonValueKind.Null or JsonValueKind.String))throw new PortalError(502,"O PriceLabs retornou uma configuração de URL inválida.");
            var text=value.GetString();
            if(text is not null&&(!Uri.TryCreate(text,UriKind.Absolute,out var uri)||uri.Scheme!="https"||!string.IsNullOrEmpty(uri.UserInfo)||!string.IsNullOrEmpty(uri.Query)||!string.IsNullOrEmpty(uri.Fragment)))
                throw new PortalError(502,"O PriceLabs retornou uma configuração de URL inválida.");
            return text;
        }
        if(!data.TryGetProperty("features",out var features)||features.ValueKind is not(JsonValueKind.Null or JsonValueKind.Object))throw new PortalError(502,"O PriceLabs retornou funcionalidades inválidas.");
        Dictionary<string,bool>? supported=null;
        if(features.ValueKind==JsonValueKind.Object)
        {
            supported=[];foreach(var p in features.EnumerateObject())
            {if(p.Value.ValueKind is not(JsonValueKind.True or JsonValueKind.False))throw new PortalError(502,"O PriceLabs retornou funcionalidades inválidas.");supported[p.Name]=p.Value.GetBoolean();}
        }
        return new(Url("sync_url"),Url("calendar_trigger_url"),Url("hook_url"),supported);
    }
    internal async Task Configure(PmsConnectionState state,CancellationToken ct)
    {
        var urls=PriceLabsPmsConnection.CallbackUrls(state);
        await Send(HttpMethod.Post,state,new{integration=new{sync_url=urls["sync_url"],calendar_trigger_url=urls["calendar_trigger_url"],hook_url=urls["hook_url"],regenerate_token=false,features=PriceLabsPmsConnection.DisabledFeatures()}},ct);
    }
}

public sealed class PriceLabsPmsRegistration(PriceLabsPmsConnection connection,PriceLabsPmsClient client,CatalogFiles files)
{
    public async Task<object> Register(PmsRegistrationInput input,bool publicHttps,CancellationToken ct)
    {
        if(!publicHttps)throw new PortalError(409,"O cadastro remoto exige as rotas publicadas no endereço HTTPS selecionado. A demonstração local não cadastra URLs reais.");
        if(!input.Confirm)throw new PortalError(400,"Confirme o cadastro das três URLs no PriceLabs.");
        PmsConnectionState state;
        using(var gate=files.Lock(PriceLabsPmsConnection.LockId))
        {
            state=await connection.State();
            if(state.Revision!=input.Revision||state.AttemptUntil>DateTimeOffset.UtcNow)throw new PortalError(409,"A conexão foi alterada ou já existe um cadastro em andamento. Atualize a tela.");
            if(connection.Credentials(state) is null)throw new PortalError(503,"Cadastre e habilite as credenciais da integração PMS.");
            state.AttemptUntil=DateTimeOffset.UtcNow.AddMinutes(5);await connection.Persist(state);
        }
        var previousRegistration=state.Registration;var submitted=false;
        try
        {
            var before=await client.Inspect(state,ct);
            if(before.Revision!=input.RemoteRevision)throw new PortalError(409,"A configuração remota mudou. Consulte o PriceLabs novamente antes de cadastrar.");
            var urls=PriceLabsPmsConnection.CallbackUrls(state);
            if((before.SyncUrl is {} s&&s!=urls["sync_url"])||(before.CalendarTriggerUrl is {} c&&c!=urls["calendar_trigger_url"])||(before.HookUrl is {} h&&h!=urls["hook_url"])||before.Features?.Any(p=>p.Value)==true)
                throw new PortalError(409,"Já existem URLs diferentes ou funcionalidades ativas no PriceLabs. Esta aba não substitui uma integração em operação.");
            using(var gate=files.Lock(PriceLabsPmsConnection.LockId))
            {state.PreviousRemote=before;state.ProbeUntil=DateTimeOffset.UtcNow.AddMinutes(5);state.Registration="sending";await connection.Persist(state);}
            submitted=true;await client.Configure(state,ct);
            var after=await client.Inspect(state,ct);
            if(after.SyncUrl!=urls["sync_url"]||after.CalendarTriggerUrl!=urls["calendar_trigger_url"]||after.HookUrl!=urls["hook_url"]||after.Features is null||PriceLabsPmsConnection.DisabledFeatures().Any(p=>!after.Features.TryGetValue(p.Key,out var enabled)||enabled)||after.Features.Any(p=>p.Value))
                throw new PortalError(409,"O PriceLabs não confirmou todas as URLs e funcionalidades. Consulte a configuração antes de repetir.");
            state.Registration="confirmed";state.RegisteredAt=DateTimeOffset.UtcNow;
            return new{confirmed=true,remote=after,productionProcessingEnabled=false};
        }
        catch{state.Registration=submitted?"uncertain":previousRegistration;throw;}
        finally
        {
            using var gate=files.Lock(PriceLabsPmsConnection.LockId);
            state.ProbeUntil=null;state.AttemptUntil=null;await connection.Persist(state);
        }
    }
}
