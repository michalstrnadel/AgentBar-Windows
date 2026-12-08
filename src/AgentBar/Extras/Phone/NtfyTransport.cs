using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using AgentBar.Core.Extras;

namespace AgentBar.Extras;

/// ntfy over `HttpClient`: a JSON publish to the server root, and a `poll=1` GET of the
/// reply topic. Ten-second timeouts, as on macOS; no redirects followed, so a server
/// that bounces the token elsewhere does not get to send it on.
public sealed class NtfyTransport : IPhoneTransport, IDisposable
{
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    public NtfyTransport()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AgentBar");
    }

    public async Task<bool> Publish(Uri server, string json, string? token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, server)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var resp = await _http.SendAsync(req);
            return (int)resp.StatusCode / 100 == 2;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public async Task<string?> Poll(string url, string? token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var resp = await _http.SendAsync(req);
            if ((int)resp.StatusCode / 100 != 2) return null;
            return await resp.Content.ReadAsStringAsync();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();
}
