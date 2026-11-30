using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>Settings › General › Panel in a browser (see docs/BROWSER-PANEL.md).</summary>
public sealed class BrowserPanelConfig
{
    /// <summary>Serve the panel to paired browsers on <see cref="Port"/> (loopback only). Requires an agent restart.</summary>
    public bool Enabled { get; set; }
    /// <summary>A loopback port, meant to sit behind <c>tailscale serve</c>, which adds HTTPS with a real certificate.</summary>
    public int Port { get; set; } = 8770;
    /// <summary>The address a browser opens, e.g. <c>https://my-mac.tail1234.ts.net</c> (what <c>tailscale serve</c> prints).</summary>
    public string? Url { get; set; }
}

/// <summary>
/// The panel in a browser (an iPad's Safari, added to its home screen) instead of the Android or iOS app.
/// <para>The agent opens a plain HTTP port on 127.0.0.1 only. <c>tailscale serve</c> puts it on the tailnet behind HTTPS
/// with a certificate the browser already trusts, so no app has to pin a self-signed one. Nothing on the LAN reaches the
/// port directly.</para>
/// <para>A browser pairs once with a one-time code from the settings page (a link or QR code). It gets a random key in an
/// HttpOnly, Secure, SameSite=Strict cookie; the agent keeps only the key's SHA-256. On this port the panel's files need
/// no key; every API call needs the cookie, and the same path allow-list as the phone over Wi-Fi.</para>
/// <para>Cross-site requests: SameSite=Strict keeps the cookie off them, and an API call must also carry the panel's
/// <c>X-PhoneBox-Panel</c> header, which a foreign page cannot add without a CORS preflight this port never answers.
/// Only GETs that cannot carry a header go without it: the read-only images and the live stream (EventSource).</para>
/// </summary>
public sealed class BrowserPanel
{
    public const string CookieName = "pb_panel";
    public const int MaxDevices = 20;
    /// <summary>A year: the cookie is renewed whenever the panel opens (see <see cref="CookieHeader"/>).</summary>
    public const int CookieMaxAgeSeconds = 365 * 24 * 3600;

    /// <summary>The GET endpoints the panel loads through &lt;img&gt;, which cannot send the panel header (same list as
    /// the iOS app's PanelProxyPolicy and the Android shell).</summary>
    public static readonly HashSet<string> ReadOnlyImagePaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/art", "/api/controls/radio-logo", "/api/apps/icon", "/api/discord/img", "/api/shortcuts/icon",
        "/api/steam/cover", "/api/wallpaper",
    };

    public enum Access
    {
        /// <summary>The panel's own files: no key needed, they hold no data.</summary>
        Static,
        /// <summary>POST /api/browser-panel/claim: trades a one-time code for the cookie.</summary>
        Claim,
        /// <summary>An API call from a paired browser.</summary>
        Api,
        /// <summary>An API path a paired browser may use, without (or with a revoked) cookie: 401, so the panel can say so.</summary>
        Unauthorized,
        Denied,
    }

    /// <summary>
    /// What a request on the browser port may reach. <paramref name="path"/> is after the <c>/agent/api</c> → <c>/api</c>
    /// rewrite. Pure, so the tests can pin every rule.
    /// </summary>
    public static Access Authorize(string method, PathString path, bool panelHeader, bool paired)
    {
        var get = method is "GET" or "HEAD";
        if (get && (path == "/panel" || path.StartsWithSegments("/panel") || path == "/favicon.ico")) return Access.Static;
        if (method == "POST" && path == "/api/browser-panel/claim") return panelHeader ? Access.Claim : Access.Denied;
        var allowed = path == "/api/browser-panel/me" || (Lan.AllowedOverLan(path)
            // never on this port: the phone app's bridge, the phone's Wi-Fi pairing and the webhook key's endpoints
            && !RequestGate.IsBridgePath(path) && !path.StartsWithSegments("/api/pair") && !Lan.IsWebhook(path)
            && !path.StartsWithSegments("/api/trackpad"));
        if (!allowed || method is not ("GET" or "HEAD" or "POST")) return Access.Denied;
        if (!paired) return Access.Unauthorized;
        if (panelHeader) return Access.Api;
        if (get && (ReadOnlyImagePaths.Contains(path.Value!) || path == "/api/stream")) return Access.Api;
        return Access.Denied;
    }

    private sealed record Device(string Id, string Name, string Hash, long Created);

    private readonly Lock _lock = new();
    private readonly string _file;
    private List<Device> _devices = [];
    private readonly Dictionary<string, long> _lastSeen = new(StringComparer.Ordinal);

    /// <summary>One-time codes for the pairing link, five minutes each (same rules as the phone's Wi-Fi pairing).</summary>
    public PairingCodes Codes { get; } = new();

    public BrowserPanel(string configDir)
    {
        _file = Path.Combine(configDir, "browser-panel.json");
        try
        {
            if (File.Exists(_file))
                _devices = JsonSerializer.Deserialize<List<Device>>(File.ReadAllText(_file), JsonOpts) ?? [];
        }
        catch (Exception ex) { Console.Error.WriteLine($"could not read {_file}: {ex.Message}"); }
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private void Persist() => AppPaths.WriteAllTextPrivate(_file, JsonSerializer.Serialize(_devices, JsonOpts));

    internal static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>A new paired browser; returns the key that goes in its cookie (never stored).</summary>
    public string Add(string? name, long nowMs)
    {
        var key = Base64Url(RandomNumberGenerator.GetBytes(32));
        var clean = new string((name ?? "").Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();
        lock (_lock)
        {
            // the oldest browser makes room: a phone that pairs again and again must not grow the file without end
            while (_devices.Count >= MaxDevices) _devices.RemoveAt(0);
            _devices.Add(new Device(Base64Url(RandomNumberGenerator.GetBytes(6)), clean.Length > 0 ? clean : "Browser", Hash(key), nowMs));
            Persist();
        }
        return key;
    }

    /// <summary>The paired browser holding <paramref name="key"/>, or null.</summary>
    public string? Find(string? key, long nowMs)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 100) return null;
        var hash = Encoding.ASCII.GetBytes(Hash(key));
        lock (_lock)
        {
            foreach (var d in _devices)
                if (CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(d.Hash)))
                {
                    _lastSeen[d.Id] = nowMs;
                    return d.Id;
                }
        }
        return null;
    }

    public string? NameOf(string id) { lock (_lock) return _devices.FirstOrDefault(d => d.Id == id)?.Name; }

    /// <summary>Unpairs one browser, or every browser with a null <paramref name="id"/>. True when something was removed.</summary>
    public bool Forget(string? id)
    {
        lock (_lock)
        {
            var removed = id is null ? _devices.Count : _devices.RemoveAll(d => d.Id == id);
            if (id is null) _devices.Clear();
            if (removed > 0) Persist();
            return removed > 0;
        }
    }

    public object[] List()
    {
        lock (_lock)
            return _devices.Select(d => (object)new { id = d.Id, name = d.Name, created = d.Created, lastSeen = _lastSeen.GetValueOrDefault(d.Id) }).ToArray();
    }

    /// <summary>The cookie for <paramref name="key"/>. Secure: the browser reaches the agent over HTTPS (tailscale serve).</summary>
    public static string CookieHeader(string key) =>
        $"{CookieName}={key}; Max-Age={CookieMaxAgeSeconds}; Path=/; Secure; HttpOnly; SameSite=Strict";

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The pairing link: the panel's address with the device name and the one-time code.</summary>
    public static string Link(string? baseUrl, string device, string code) =>
        $"{(baseUrl ?? "").TrimEnd('/')}/panel/?device={Uri.EscapeDataString(device)}&pair={Uri.EscapeDataString(code)}";

    /// <summary>A usable address for the link: https://host[:port], nothing else (the settings field takes free text).</summary>
    public static string? CleanUrl(string? url) =>
        Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host.Length > 0
            ? u.GetLeftPart(UriPartial.Authority) : null;
}

internal sealed record BrowserPanelClaim(string? Code, string? Name);
