using IcmChatBuddy.Web.Chat;
using IcmChatBuddy.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

#pragma warning disable EXTEXP0001 // see RemoveAllResilienceHandlers below
builder.Services.AddHttpClient<ChatApiClient>(http =>
    {
        // Resolved by Aspire service discovery (the AppHost references the API by this name).
        http.BaseAddress = new Uri("https+http://IcmChatApi");
        // A queued answer on a CPU model can take a minute; the API has its own queue limit.
        http.Timeout = TimeSpan.FromMinutes(3);
    })
    // The default resilience handler times out an attempt after 10 s and retries: for an answer that takes 7-13 s,
    // that means a second model call and a second rate-limit token for one question. Chat calls are not retried.
    // EXTEXP0001: experimental API in the stable Microsoft.Extensions.Http.Resilience package; the alternative
    // (re-tuning the named standard options: timeouts, retry predicate, breaker window) is easier to get wrong.
    .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapDefaultEndpoints();

app.Run();
