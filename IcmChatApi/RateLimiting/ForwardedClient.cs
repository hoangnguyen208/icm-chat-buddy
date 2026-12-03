using Microsoft.AspNetCore.HttpOverrides;

namespace IcmChatApi.RateLimiting;

public static class ForwardedClient
{
    /// <summary>
    /// The web UI calls this API from its server, so without this every browser user would share the UI server's
    /// rate-limit bucket. The UI forwards the browser's IP in X-Forwarded-For; it is honored ONLY from known proxies
    /// (loopback by default), so a client calling the API directly cannot spoof another IP to get a fresh bucket.
    /// In Azure, add the UI's network to KnownIPNetworks.
    /// </summary>
    public static IApplicationBuilder UseForwardedClientAddress(this IApplicationBuilder app) =>
        app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor });
}
