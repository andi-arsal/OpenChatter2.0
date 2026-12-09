using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var contentRoot = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot"))
    ? AppContext.BaseDirectory
    : Directory.GetCurrentDirectory();
builder.WebHost.UseContentRoot(contentRoot);
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.ClearProviders();
builder.Services.AddSingleton(new ChatSettings());
builder.Services.AddHttpClient("llama", client => client.Timeout = Timeout.InfiniteTimeSpan);
var app = builder.Build();
var settings = app.Services.GetRequiredService<ChatSettings>();
var sessionKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        var supplied = context.Request.Headers["X-OpenChatter-Key"].ToString();
        if (supplied.Length != sessionKey.Length ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(sessionKey)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/config", () => Results.Json(new { endpoint = settings.Endpoint, model = settings.Model }));
app.MapPost("/api/config", async (ConfigRequest request) =>
{
    if (!Uri.TryCreate(request.Endpoint, UriKind.Absolute, out var uri) ||
        (uri.Scheme != "http" && uri.Scheme != "https"))
        return Results.BadRequest(new { error = "Alamat server harus berupa URL HTTP atau HTTPS." });
    if (string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 200)
        return Results.BadRequest(new { error = "Nama model tidak valid." });
    settings.Endpoint = uri.ToString().TrimEnd('/');
    settings.Model = request.Model.Trim();
    await settings.SaveAsync();
    return Results.Ok(new { endpoint = settings.Endpoint, model = settings.Model });
});

app.MapGet("/api/models", async (IHttpClientFactory factory, CancellationToken ct) =>
{
    try
    {
        using var response = await factory.CreateClient("llama").GetAsync(settings.Endpoint + "/v1/models", ct);
        var json = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode) return Results.Json(new { error = "Server model tidak dapat dihubungi." }, statusCode: 502);
        using var doc = JsonDocument.Parse(json);
        var models = doc.RootElement.GetProperty("data").EnumerateArray()
            .Select(x => x.TryGetProperty("id", out var id) ? id.GetString() : null)
            .Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        return Results.Ok(new { models, selected = settings.Model });
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
    {
        return Results.Json(new { error = "Tidak terhubung ke llama-server. Pastikan server berjalan dan alamatnya benar." }, statusCode: 502);
    }
});

app.MapPost("/api/chat", async (ChatRequest request, HttpContext context, IHttpClientFactory factory) =>
{
    if (request.Messages is not { Count: > 0 and <= 100 } || request.Messages.Any(m =>
        (m.Role != "user" && m.Role != "assistant" && m.Role != "system") || m.Content.Length > 100_000))
        return Results.BadRequest(new { error = "Riwayat percakapan tidak valid." });

    using var body = new StringContent(JsonSerializer.Serialize(new
    {
        model = settings.Model, messages = request.Messages, stream = true
    }), Encoding.UTF8, "application/json");
    using var upstream = new HttpRequestMessage(HttpMethod.Post, settings.Endpoint + "/v1/chat/completions") { Content = body };
    HttpResponseMessage response;
    try { response = await factory.CreateClient("llama").SendAsync(upstream, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    { return Results.Problem("Tidak dapat menghubungi llama-server. Periksa server dan alamatnya.", statusCode: 502); }

    using (response)
    {
        if (!response.IsSuccessStatusCode)
            return Results.Problem("llama-server menolak permintaan chat.", statusCode: 502);
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        await using var stream = await response.Content.ReadAsStreamAsync(context.RequestAborted);
        using var reader = new StreamReader(stream);
        while (!context.RequestAborted.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(context.RequestAborted);
            if (line is null) break;
            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                var data = line[6..];
                if (data == "[DONE]") { await context.Response.WriteAsync("data: [DONE]\n\n", context.RequestAborted); break; }
                try
                {
                    using var chunk = JsonDocument.Parse(data);
                    var content = chunk.RootElement.GetProperty("choices")[0].GetProperty("delta");
                    if (content.TryGetProperty("content", out var text) && text.ValueKind == JsonValueKind.String)
                        await context.Response.WriteAsync("data: " + JsonSerializer.Serialize(text.GetString()) + "\n\n", context.RequestAborted);
                }
                catch (JsonException) { }
                await context.Response.Body.FlushAsync(context.RequestAborted);
            }
        }
    }
    return Results.Empty;
});

await app.StartAsync();
var serverAddresses = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
    .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>();
var address = serverAddresses!.Addresses.Single();
var browserUrl = address + "/?key=" + sessionKey;
Console.WriteLine($"Open Chatter berjalan di {browserUrl}");
try { Process.Start(new ProcessStartInfo(browserUrl) { UseShellExecute = true }); }
catch { Console.WriteLine("Buka alamat di atas secara manual di browser."); }
await app.WaitForShutdownAsync();

record ConfigRequest(string Endpoint, string Model);
record ChatRequest(List<ChatMessage> Messages);
record ChatMessage(string Role, string Content);

sealed class ChatSettings
{
    private readonly string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenChatter", "cross-platform.json");
    public string Endpoint { get; set; } = "http://127.0.0.1:8080";
    public string Model { get; set; } = "local-model";
    public async Task SaveAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(this));
    }
    public ChatSettings()
    {
        try
        {
            if (File.Exists(file))
            {
                var saved = JsonSerializer.Deserialize<ChatSettings>(File.ReadAllText(file));
                if (saved is not null) { Endpoint = saved.Endpoint; Model = saved.Model; }
            }
        }
        catch (IOException) { }
        catch (JsonException) { }
    }
}
