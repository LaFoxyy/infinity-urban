using System.Net.Mail;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;

namespace InfinityUrban.Web;

public sealed record PasswordRecoveryRequest(string? Email);
public sealed record RecoveryLinkInput(string? AccessToken,string? TokenHash);
public sealed record RecoveredPasswordInput(string? Password,string? ConfirmPassword);

// A recovery grant can change only its own Supabase password. It is never a portal login,
// and it cannot assign roles, approve an account, select a user ID or refresh tokens.
public sealed class PasswordRecoverySessions(IDataProtectionProvider protection):IDisposable
{
    private const string Cookie="urban-infinity.password-recovery";
    private readonly IDataProtector protector=protection.CreateProtector("urban.password-recovery.v1");
    private readonly MemoryCache grants=new(new MemoryCacheOptions{SizeLimit=512});
    public sealed class Grant(string token,string userId){public string Token{get;}=token;public string UserId{get;}=userId;public int Busy;}
    private static CookieOptions Options(HttpContext context)=>new(){HttpOnly=true,Secure=context.Request.IsHttps,SameSite=SameSiteMode.Strict,Path="/api/auth/recovery",MaxAge=TimeSpan.FromMinutes(15),IsEssential=true};
    public void Issue(HttpContext context,string token,string userId)
    {
        var id=Guid.NewGuid().ToString("N");grants.Set(id,new Grant(token,userId),new MemoryCacheEntryOptions{AbsoluteExpirationRelativeToNow=TimeSpan.FromMinutes(15),Size=1});
        context.Response.Cookies.Append(Cookie,protector.Protect(id),Options(context));
    }
    public (string Id,Grant Value) Read(HttpContext context)
    {
        try
        {
            var value=context.Request.Cookies[Cookie];var id=value is null?null:protector.Unprotect(value);
            if(id is not null&&grants.TryGetValue<Grant>(id,out var grant)&&grant is not null)return(id,grant);
        }catch(System.Security.Cryptography.CryptographicException){}
        throw new PortalError(400,"A recuperação expirou. Abra o link do email novamente ou solicite outro.");
    }
    public void Remove(HttpContext context,string id){grants.Remove(id);context.Response.Cookies.Delete(Cookie,Options(context));}
    public void Dispose()=>grants.Dispose();
}

public static class PasswordRecoveryEndpoints
{
    public static void MapPasswordRecovery(this WebApplication app)
    {
        app.MapPost("/api/auth/recovery",async(PasswordRecoveryRequest input,SupabaseAuth auth,HttpContext context)=>
        {
            var email=input.Email?.Trim();
            if(string.IsNullOrEmpty(email)||email.Length>254||!MailAddress.TryCreate(email,out var address)||address.Address!=email)throw new PortalError(400,"Informe um email válido para recuperar a senha.");
            await auth.RequestPasswordRecovery(email,context.RequestAborted);
            return Results.Ok(new{message="Se houver uma conta com esse email, você receberá um link para redefinir a senha. Confira também a pasta de spam."});
        }).RequireRateLimiting("recovery-email");
        app.MapPost("/api/auth/recovery/session",async(RecoveryLinkInput input,SupabaseAuth auth,PasswordRecoverySessions sessions,HttpContext context)=>
        {
            var access=input.AccessToken;var hash=input.TokenHash;
            if((string.IsNullOrEmpty(access)==string.IsNullOrEmpty(hash))||access?.Length>8192||hash?.Length>512)throw new PortalError(400,"O link de recuperação é inválido ou expirou. Solicite um novo link.");
            if(!string.IsNullOrEmpty(hash))access=await auth.VerifyRecoveryHash(hash,context.RequestAborted);
            // GetUser validates the bearer with Supabase; browser metadata and user IDs are ignored.
            var user=await auth.GetUser(access!,context.RequestAborted)??throw new PortalError(400,"O link de recuperação é inválido ou expirou. Solicite um novo link.");
            sessions.Issue(context,access!,user.Id);
            return Results.Ok(new{canReset=true});
        }).RequireRateLimiting("recovery-session");
        app.MapPost("/api/auth/recovery/password",async(RecoveredPasswordInput input,SupabaseAuth auth,PasswordRecoverySessions sessions,HttpContext context)=>
        {
            if(string.IsNullOrEmpty(input.Password)||input.Password.Length is <8 or >4096||input.Password!=input.ConfirmPassword)throw new PortalError(400,"Informe uma senha com pelo menos 8 caracteres e confirme a mesma senha.");
            var (id,grant)=sessions.Read(context);
            if(Interlocked.CompareExchange(ref grant.Busy,1,0)!=0)throw new PortalError(409,"A alteração da senha já está em andamento.");
            try
            {
                var user=await auth.GetUser(grant.Token,context.RequestAborted);
                if(user?.Id!=grant.UserId){sessions.Remove(context,id);throw new PortalError(400,"O link de recuperação é inválido ou expirou. Solicite um novo link.");}
                await auth.UpdateRecoveredPassword(grant.Token,grant.UserId,input.Password,context.RequestAborted);
                sessions.Remove(context,id);
                try{await auth.RevokeRecoverySession(grant.Token,context.RequestAborted);}catch(HttpRequestException){}catch(TaskCanceledException){}
                await context.SignOutAsync();
                return Results.Ok(new{message="Senha alterada com sucesso. Entre com sua nova senha."});
            }
            finally{Interlocked.Exchange(ref grant.Busy,0);}
        }).RequireRateLimiting("recovery-session");
    }
}
