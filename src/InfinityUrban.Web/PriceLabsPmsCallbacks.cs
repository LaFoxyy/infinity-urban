using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace InfinityUrban.Web;

public sealed record PmsReceipt(string Kind,string RequestId,DateTimeOffset ReceivedAt,string Outcome,string? ListingId,int DayCount);
public sealed class PriceLabsPmsInbox(CatalogFiles files,IDataProtectionProvider protection)
{
    private readonly SemaphoreSlim gate=new(1,1);
    private readonly IDataProtector protector=protection.CreateProtector("infinity-urban.pricelabs-pms.inbox.v1");
    private async Task<SqliteConnection> Open(CancellationToken ct)
    {
        Directory.CreateDirectory(files.DirectoryPath);
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(files.DirectoryPath,"pricelabs-pms.db"),DefaultTimeout=30}.ToString());
        await db.OpenAsync(ct);using var schema=db.CreateCommand();
        schema.CommandText="CREATE TABLE IF NOT EXISTS Receipts (Id TEXT PRIMARY KEY, Hash TEXT NOT NULL, Summary TEXT NOT NULL, Payload TEXT NULL, ReceivedAt TEXT NOT NULL);";
        await schema.ExecuteNonQueryAsync(ct);return db;
    }
    public async Task Record(PmsReceipt receipt,byte[] body,CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await using var db=await Open(ct);using var transaction=db.BeginTransaction();
            var id=receipt.Kind+":"+receipt.RequestId;var hash=Convert.ToHexString(SHA256.HashData(body));
            using var query=db.CreateCommand();query.Transaction=transaction;query.CommandText="SELECT Hash FROM Receipts WHERE Id=$id";query.Parameters.AddWithValue("$id",id);
            if(await query.ExecuteScalarAsync(ct) is string previous)
            {if(previous!=hash)throw new PortalError(409,"O identificador do recebimento foi reutilizado com outro conteúdo.");return;}
            using var insert=db.CreateCommand();insert.Transaction=transaction;
            insert.CommandText="INSERT INTO Receipts VALUES ($id,$hash,$summary,$body,$at)";
            insert.Parameters.AddWithValue("$id",id);insert.Parameters.AddWithValue("$hash",hash);insert.Parameters.AddWithValue("$summary",JsonSerializer.Serialize(receipt,JsonSerializerOptions.Web));
            insert.Parameters.AddWithValue("$body",protector.Protect(Convert.ToBase64String(body)));insert.Parameters.AddWithValue("$at",receipt.ReceivedAt.UtcDateTime.ToString("O"));await insert.ExecuteNonQueryAsync(ct);
            // At most 50 encrypted bodies (max 256 KiB each) and 500 lightweight deduplication records.
            using var trim=db.CreateCommand();trim.Transaction=transaction;
            trim.CommandText="UPDATE Receipts SET Payload=NULL WHERE Id NOT IN (SELECT Id FROM Receipts ORDER BY rowid DESC LIMIT 50); DELETE FROM Receipts WHERE Id NOT IN (SELECT Id FROM Receipts ORDER BY rowid DESC LIMIT 500);";
            await trim.ExecuteNonQueryAsync(ct);await transaction.CommitAsync(ct);
        }
        finally{gate.Release();}
    }
    public async Task<PmsReceipt[]> Recent(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await using var db=await Open(ct);using var query=db.CreateCommand();query.CommandText="SELECT Summary FROM Receipts ORDER BY rowid DESC LIMIT 50";
            await using var rows=await query.ExecuteReaderAsync(ct);var result=new List<PmsReceipt>();
            while(await rows.ReadAsync(ct))result.Add(JsonSerializer.Deserialize<PmsReceipt>(rows.GetString(0),JsonSerializerOptions.Web)!);return result.ToArray();
        }
        finally{gate.Release();}
    }
}

public static class PriceLabsPmsSignature
{
    public static string Hash(string token,byte[] bytes)=>Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token),bytes));
    private static bool Same(string actual,string expected)
    {
        if(actual.Length!=64)return false;
        try{return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actual),Convert.FromHexString(expected));}catch(FormatException){return false;}
    }
    public static bool Verify(string token,string source,string timestamp,string requestId,string signedHeaders,string signedBody,byte[] body)
    {
        if(signedHeaders.Length>80||signedBody.Length!=64||source.Length is <1 or >100||timestamp.Length is <1 or >64||requestId.Length>64)return false;
        var version=signedHeaders.StartsWith("v1.",StringComparison.Ordinal)?"v1":null;
        if(version is null&&signedHeaders.Contains('.'))return false;
        var combined=(version is null?"":"v1:")+source+":"+timestamp+":"+requestId;
        var expected=Hash(token,Encoding.UTF8.GetBytes(combined));
        if(!Same(version is null?signedHeaders:signedHeaders[3..],expected))return false;
        return Same(signedBody,Hash(token,Encoding.UTF8.GetBytes(signedHeaders).Concat(body).ToArray()));
    }
    public static bool Fresh(string value,DateTimeOffset now)
    {
        DateTimeOffset timestamp;
        if(long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var number))
        {try{timestamp=value.Length>10?DateTimeOffset.FromUnixTimeMilliseconds(number):DateTimeOffset.FromUnixTimeSeconds(number);}catch(ArgumentOutOfRangeException){return false;}}
        else if(!DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out timestamp))return false;
        return (now-timestamp).Duration()<=TimeSpan.FromMinutes(10);
    }
}

public sealed class PriceLabsPmsCallbacks(PriceLabsPmsConnection connection,PriceLabsPmsInbox inbox)
{
    public const int BodyLimit=256*1024;
    private static readonly HashSet<string> Paths=["/api/pricelabs-pms/callbacks/sync","/api/pricelabs-pms/callbacks/calendar","/api/pricelabs-pms/callbacks/hook"];
    public static bool IsCallback(PathString path)=>Paths.Contains(path.Value??"");
    public async Task<IResult> Receive(string kind,HttpContext context)
    {
        var ct=context.RequestAborted;var state=await connection.State();var credentials=connection.Credentials(state);
        if(credentials is null)throw new PortalError(503,"O recebimento PriceLabs PMS está desativado.");
        if(!context.Request.HasJsonContentType())throw new PortalError(415,"Envie uma mensagem JSON.");
        if(context.Request.ContentLength>BodyLimit)throw new PortalError(413,"A mensagem excede o limite do recebimento.");
        using var buffer=new MemoryStream();var chunk=new byte[8192];int read;
        while((read=await context.Request.Body.ReadAsync(chunk,ct))>0){if(buffer.Length+read>BodyLimit)throw new PortalError(413,"A mensagem excede o limite do recebimento.");await buffer.WriteAsync(chunk.AsMemory(0,read),ct);}
        var body=buffer.ToArray();JsonDocument document;
        try{document=JsonDocument.Parse(body);}catch(JsonException){throw new PortalError(400,"Mensagem JSON inválida.");}
        using(document)
        {
            var root=document.RootElement;if(root.ValueKind!=JsonValueKind.Object)throw new PortalError(400,"Mensagem JSON inválida.");
            string Header(string name)=>context.Request.Headers[name].Count==1?context.Request.Headers[name].ToString():"";
            var now=DateTimeOffset.UtcNow;
            var isProbe=root.EnumerateObject().Count()==1&&root.TryGetProperty("verify",out var verify)&&verify.ValueKind==JsonValueKind.True;
            var authHeaders=new[]{"X-SOURCE","X-PL-TIMESTAMP","X-PL-REQUESTID","X-PL-SIGNED-HEADERS","X-PL-SIGNED-BODY"};
            if(isProbe&&!authHeaders.Any(h=>context.Request.Headers.ContainsKey(h)))
            {
                if(state.ProbeUntil is null||state.ProbeUntil<now||state.AttemptUntil is null||state.AttemptUntil<now)throw new PortalError(403,"O teste de URL não está autorizado neste momento.");
                await inbox.Record(new(kind,Guid.NewGuid().ToString("D"),now,"url_verified",null,0),body,ct);
                return Results.Ok(new{verified=true});
            }
            var id=Header("X-PL-REQUESTID");var timestamp=Header("X-PL-TIMESTAMP");
            if(!Guid.TryParse(id,out _)||!PriceLabsPmsSignature.Verify(credentials.Token,Header("X-SOURCE"),timestamp,id,Header("X-PL-SIGNED-HEADERS"),Header("X-PL-SIGNED-BODY"),body)||!PriceLabsPmsSignature.Fresh(timestamp,now))
                throw new PortalError(401,"A assinatura do recebimento PriceLabs é inválida ou expirou.");
            var payload=root;
            if(root.TryGetProperty("data",out var wrapped)&&wrapped.ValueKind==JsonValueKind.Object)payload=wrapped;
            var listing=PriceLabsClient.Text(payload,"listing_id");var dayCount=0;
            if(kind=="sync")
            {
                if(string.IsNullOrWhiteSpace(listing)||listing.Length>200||!payload.TryGetProperty("data",out var days)||days.ValueKind!=JsonValueKind.Array||days.GetArrayLength() is <1 or >730)throw new PortalError(400,"A mensagem de preços não contém apartamento e calendário válidos.");
                var dates=new HashSet<DateOnly>();
                foreach(var day in days.EnumerateArray())
                {
                    if(!DateOnly.TryParseExact(PriceLabsClient.Text(day,"date"),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)||!dates.Add(date)||PriceLabsClient.Number(day,"price") is null or <=0 or >10000000)
                        throw new PortalError(400,"A mensagem de preços contém data ou diária inválida.");
                }
                dayCount=days.GetArrayLength();
            }
            if(kind=="calendar"&& (string.IsNullOrWhiteSpace(listing)||listing.Length>200||!DateOnly.TryParseExact(PriceLabsClient.Text(payload,"start_date"),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var from)||!DateOnly.TryParseExact(PriceLabsClient.Text(payload,"end_date"),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var to)||to<from||to.DayNumber-from.DayNumber>730))
                throw new PortalError(400,"A solicitação de calendário é inválida.");
            await inbox.Record(new(kind,id,now,kind=="hook"?"notification_received":"pending_processing",listing,dayCount),body,ct);
            if(kind=="hook")return Results.Ok(new{received=true});
            // HTTP 200 means processed in the connector contract. Never acknowledge prices or calendar refresh as applied.
            return Results.Json(new{received=true,applied=false,error="Recebimento registrado para conferência. O processamento de produção ainda está desativado."},statusCode:503);
        }
    }
}
