using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using InfinityUrban.Web;
using Microsoft.Extensions.DependencyInjection;

static class RecoveryChecks
{
    public static async Task Run(IServiceProvider services,Uri address,FakeSupabase fake,Action<bool,string> check)
    {
        using var handler=new HttpClientHandler{CookieContainer=new(),AllowAutoRedirect=false};using var browser=new HttpClient(handler){BaseAddress=address};
        async Task<string> Form(){var result=await browser.GetFromJsonAsync<JsonElement>("/api/auth/form");return result.GetProperty("csrfToken").GetString()!;}
        async Task<HttpResponseMessage> Post(string path,object input,string? csrf){using var request=new HttpRequestMessage(HttpMethod.Post,path){Content=JsonContent.Create(input)};if(csrf is not null)request.Headers.Add("X-CSRF-Token",csrf);return await browser.SendAsync(request);}
        var initialCalls=fake.Calls;var writes=fake.Writes;var status=fake.TargetStatus;var role=fake.TargetRole;
        using(var noCsrf=await Post("/api/auth/recovery",new{email="test@example.com"},null))check(noCsrf.StatusCode==HttpStatusCode.BadRequest&&fake.Calls==initialCalls,"Password recovery requires CSRF before contacting Supabase");
        using(var invalid=await Post("/api/auth/recovery",new{email="invalid"},await Form()))check(invalid.StatusCode==HttpStatusCode.BadRequest&&fake.RecoveryEmails==0,"Invalid recovery email never reaches the provider");
        string success;
        using(var sent=await Post("/api/auth/recovery",new{email="ana@example.com",redirectTo="https://attacker.invalid"},await Form()))
        {
            success=await sent.Content.ReadAsStringAsync();
            check(sent.IsSuccessStatusCode&&fake.RecoveryEmails==1&&fake.RecoveryRedirect=="https://app.urbaninfinity.com.br/login"&&fake.RecoveryPayload.EnumerateObject().Count()==1,"Recovery sends the email to Supabase with a fixed safe redirect and no forged fields");
        }
        fake.RecoveryMode="missing";
        using(var missing=await Post("/api/auth/recovery",new{email="missing@example.com"},await Form()))check(missing.IsSuccessStatusCode&&await missing.Content.ReadAsStringAsync()==success,"Recovery responses do not reveal whether an account exists");fake.RecoveryMode="ok";
        using(var invalidToken=await Post("/api/auth/recovery/session",new{accessToken="invalid-bearer"},await Form()))check(invalidToken.StatusCode==HttpStatusCode.BadRequest,"Invalid recovery bearers cannot create a password reset capability");
        using(var noGrant=await Post("/api/auth/recovery/password",new{password="new-fake-password!",confirmPassword="new-fake-password!"},await Form()))check(noGrant.StatusCode==HttpStatusCode.BadRequest&&fake.RecoveryUpdates==0,"Knowing an email does not authorize a password change");
        using(var both=await Post("/api/auth/recovery/session",new{accessToken=FakeSupabase.RecoveryToken,tokenHash="valid-recovery-hash"},await Form()))check(both.StatusCode==HttpStatusCode.BadRequest,"Ambiguous recovery token formats are rejected");
        using(var begin=await Post("/api/auth/recovery/session",new{accessToken=FakeSupabase.RecoveryToken,userId=FakeSupabase.CurrentId,role="master"},await Form()))
        {
            var body=await begin.Content.ReadAsStringAsync();var cookies=begin.Headers.GetValues("Set-Cookie").ToArray();
            check(begin.IsSuccessStatusCode&&!body.Contains(FakeSupabase.RecoveryToken)&&cookies.Any(c=>c.StartsWith("urban-infinity.password-recovery=")&&c.Contains("httponly",StringComparison.OrdinalIgnoreCase)&&c.Contains("samesite=strict",StringComparison.OrdinalIgnoreCase)&&!c.Contains(FakeSupabase.RecoveryToken))&&!cookies.Any(c=>c.StartsWith("urban-infinity.session=")),"Recovery creates an encrypted short-lived capability, never a portal login or browser bearer");
        }
        check((await browser.GetAsync("/api/auth/session")).StatusCode==HttpStatusCode.Unauthorized,"Recovery never bypasses normal login and approval");
        using(var mismatch=await Post("/api/auth/recovery/password",new{password="new-fake-password!",confirmPassword="different"},await Form()))check(mismatch.StatusCode==HttpStatusCode.BadRequest&&fake.RecoveryUpdates==0,"Mismatched passwords do not reach Supabase");
        fake.RecoveryMode="weak";
        using(var weak=await Post("/api/auth/recovery/password",new{password="new-fake-password!",confirmPassword="new-fake-password!"},await Form()))check(weak.StatusCode==HttpStatusCode.BadRequest&&(await weak.Content.ReadAsStringAsync()).Contains("requisitos"),"Provider password policies are preserved with actionable errors");fake.RecoveryMode="ok";
        var before=fake.RecoveryUpdates;
        using(var updated=await Post("/api/auth/recovery/password",new{password="new-fake-password!",confirmPassword="new-fake-password!",userId=FakeSupabase.CurrentId,status="approved"},await Form()))
        {
            check(updated.IsSuccessStatusCode&&fake.RecoveryUpdates==before+1&&fake.RecoveryUpdatePayload.EnumerateObject().Count()==1&&fake.RecoveryUpdatePayload.GetProperty("password").GetString()=="new-fake-password!"&&fake.RecoveryRevoked,"Reset changes only the verified user's password and revokes its recovery session");
        }
        using(var replay=await Post("/api/auth/recovery/password",new{password="another-fake-password!",confirmPassword="another-fake-password!"},await Form()))check(replay.StatusCode==HttpStatusCode.BadRequest&&fake.RecoveryUpdates==before+1,"Consumed password reset capabilities cannot be replayed");
        fake.RecoveryRevoked=false;
        using(var hash=await Post("/api/auth/recovery/session",new{tokenHash="valid-recovery-hash"},await Form()))check(hash.IsSuccessStatusCode,"Custom recovery token-hash links are verified with type recovery");
        fake.RecoveryExpired=true;
        using(var expired=await Post("/api/auth/recovery/password",new{password="new-fake-password!",confirmPassword="new-fake-password!"},await Form()))check(expired.StatusCode==HttpStatusCode.BadRequest&&fake.RecoveryUpdates==before+1,"Expired provider sessions cannot change a password even with a valid local cookie");fake.RecoveryExpired=false;
        using var scope=services.CreateScope();var auth=scope.ServiceProvider.GetRequiredService<SupabaseAuth>();fake.RecoveryMode="unavailable";
        try{await auth.RequestPasswordRecovery("fake@example.com",default);throw new Exception("SMTP failure ignored");}catch(PortalError e){check(e.Status==503&&!e.Message.Contains("PRIVATE"),"SMTP failures produce controlled errors without leaking provider internals");}
        fake.RecoveryMode="limit";try{await auth.RequestPasswordRecovery("fake@example.com",default);throw new Exception("Provider rate limit ignored");}catch(PortalError e){check(e.Status==429,"Provider recovery rate limits are respected");}fake.RecoveryMode="ok";
        check(fake.TargetRole==role&&fake.TargetStatus==status&&fake.Writes==writes,"Password recovery changes no profile approvals, account roles or business data");
    }
}
