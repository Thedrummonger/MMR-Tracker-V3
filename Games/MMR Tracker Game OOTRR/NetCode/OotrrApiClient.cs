using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MMR_Tracker_Game_OOTRR.NetCode;

internal sealed record OotrrSnapshot(JsonElement State, JsonElement Items)
{
    public long Sequence => State.GetProperty("seq").GetInt64();
    public string Slot => State.GetProperty("source").GetProperty("slot").GetString()!;
    public string Checksum => State.GetProperty("seed").GetProperty("checksum").GetString()!;

    public bool HasSameProgress(OotrrSnapshot other) =>
        StringComparer.OrdinalIgnoreCase.Equals(Checksum, other.Checksum) && Slot == other.Slot &&
        State.GetProperty("locations").GetRawText() == other.State.GetProperty("locations").GetRawText() &&
        Items.GetProperty("state").GetRawText() == other.Items.GetProperty("state").GetRawText();
}

/// <summary>The stock v0.6.2 HTTP API. Events only wake the snapshot reader.</summary>
internal sealed class OotrrApiClient : IDisposable
{
    private readonly HttpClient http;
    public OotrrApiClient(Uri address, string token)
    {
        http = new(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = address, Timeout = TimeSpan.FromSeconds(10),
        };
        http.DefaultRequestHeaders.Add("x-ootrr-token", token);
        http.DefaultRequestHeaders.Add("Origin", address.GetLeftPart(UriPartial.Authority));
    }

    public async Task<JsonElement> GetAsync(string path, CancellationToken token)
    {
        using var response = await http.GetAsync(path, token).ConfigureAwait(false);
        return await ReadAsync(response, token).ConfigureAwait(false);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidOperationException("OoTRR refused access. Use the current token from its browser URL; remote access also needs ootrr serve --lan.");
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"OoTRR API returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token).ConfigureAwait(false);
    }

    public async Task PostAsync(string path, object body, CancellationToken token)
    {
        // The stock HTTP server rejects chunked request bodies. A buffered
        // payload lets HttpClient send the Content-Length it requires.
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
        content.Headers.ContentType = new("application/json");
        using var response = await http.PostAsync(path, content, token).ConfigureAwait(false);
        await ReadAsync(response, token).ConfigureAwait(false);
    }

    public Task ConfigureViewAsync(CancellationToken token) => PostAsync("api/tracker/mode", new
    {
        mode = "all", dream = true,
        kinds = OotrrData.Metadata.GetProperty("trackerKinds").EnumerateArray().Select(x => x.GetString()).ToArray(),
    }, token);

    public async Task<OotrrSnapshot> SnapshotAsync(string checksum, string? slot, CancellationToken token)
    {
        // The API has separate state and inventory endpoints. Retry a save that
        // changes between them rather than mixing two slots or two save versions.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var state = await GetAsync("api/tracker/state", token).ConfigureAwait(false);
            Validate(state, checksum, slot);
            var items = await GetAsync("api/tracker/items", token).ConfigureAwait(false);
            var after = await GetAsync("api/tracker/state", token).ConfigureAwait(false);
            Validate(after, checksum, slot);
            var source = state.GetProperty("source");
            var next = after.GetProperty("source");
            if (source.GetProperty("slot").GetString() != next.GetProperty("slot").GetString() ||
                source.GetProperty("reads").GetInt64() != next.GetProperty("reads").GetInt64() ||
                state.GetProperty("seq").GetInt64() != after.GetProperty("seq").GetInt64()) continue;
            if (!items.GetProperty("live").GetBoolean() || items.GetProperty("slot").GetString() != next.GetProperty("slot").GetString())
                throw new InvalidOperationException("OoTRR has no inventory snapshot for the selected save. Configure its Tracker save source and save in the game.");
            return new(after, items);
        }
        throw new InvalidOperationException("OoTRR's save changed while reading it; waiting for a consistent snapshot.");
    }

    private static void Validate(JsonElement state, string checksum, string? slot)
    {
        var seed = state.GetProperty("seed");
        if (!seed.GetProperty("loaded").GetBoolean() || !StringComparer.OrdinalIgnoreCase.Equals(seed.GetProperty("checksum").GetString(), checksum))
            throw new InvalidOperationException("The OoTRR API and this tracker have different seeds. Load the matching .ootrr file before reconnecting.");
        var source = state.GetProperty("source");
        if (source.GetProperty("error").ValueKind != JsonValueKind.Null || source.GetProperty("reads").GetInt64() == 0 ||
            source.GetProperty("slot").ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("OoTRR has no readable save. Configure its Tracker save source and save in the game.");
        if (slot is not null && source.GetProperty("slot").GetString() != slot)
            throw new InvalidOperationException($"OoTRR switched save slots. Select {slot} in its Tracker or reconnect for the new slot.");
        if (state.GetProperty("mode").GetString() != "all" ||
            !state.GetProperty("dream").GetBoolean() || state.GetProperty("kinds").EnumerateArray().Any(k => !k.GetProperty("on").GetBoolean()))
            throw new InvalidOperationException("OoTRR's visibility filters changed. Reconnect to include every check again.");
    }

    public void Dispose() => http.Dispose();
}
