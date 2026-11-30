using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>The panel in a browser (BrowserPanel.cs): the browser port's rules, the paired-browser store and the gate.</summary>
public sealed class BrowserPanelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pb-browser-" + Guid.NewGuid().ToString("N"));

    public BrowserPanelTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Theory]
    [InlineData("GET", "/panel", false, false)]
    [InlineData("GET", "/panel/", false, false)]
    [InlineData("GET", "/panel/main.js", false, false)]
    [InlineData("GET", "/panel/widgets/time.js", false, false)]
    [InlineData("GET", "/favicon.ico", false, false)]
    public void PanelFilesNeedNoKey(string method, string path, bool header, bool paired) =>
        Assert.Equal(BrowserPanel.Access.Static, BrowserPanel.Authorize(method, path, header, paired));

    [Fact]
    public void ClaimNeedsThePanelHeader()
    {
        Assert.Equal(BrowserPanel.Access.Claim, BrowserPanel.Authorize("POST", "/api/browser-panel/claim", true, false));
        Assert.Equal(BrowserPanel.Access.Denied, BrowserPanel.Authorize("POST", "/api/browser-panel/claim", false, false));
        Assert.Equal(BrowserPanel.Access.Denied, BrowserPanel.Authorize("GET", "/api/browser-panel/claim", true, true));
    }

    [Theory]
    [InlineData("GET", "/api/state")]
    [InlineData("GET", "/api/config")]
    [InlineData("POST", "/api/media/play")]
    [InlineData("POST", "/api/run/abc")]
    [InlineData("GET", "/api/browser-panel/me")]
    public void PhoneApiNeedsTheCookieAndTheHeader(string method, string path)
    {
        Assert.Equal(BrowserPanel.Access.Api, BrowserPanel.Authorize(method, path, true, true));
        Assert.Equal(BrowserPanel.Access.Unauthorized, BrowserPanel.Authorize(method, path, true, false));
        // a cross-site form or <img> carries no header
        Assert.Equal(BrowserPanel.Access.Denied, BrowserPanel.Authorize(method, path, false, true));
    }

    [Theory]
    [InlineData("/api/art")]
    [InlineData("/api/shortcuts/icon")]
    [InlineData("/api/wallpaper")]
    [InlineData("/api/stream")]
    public void ImagesAndTheStreamGoWithoutTheHeaderButNotWithoutTheCookie(string path)
    {
        Assert.Equal(BrowserPanel.Access.Api, BrowserPanel.Authorize("GET", path, false, true));
        Assert.Equal(BrowserPanel.Access.Unauthorized, BrowserPanel.Authorize("GET", path, false, false));
        Assert.Equal(BrowserPanel.Access.Denied, BrowserPanel.Authorize("POST", path, false, true));
    }

    [Theory]
    [InlineData("GET", "/")]
    [InlineData("GET", "/api/settings")]
    [InlineData("PUT", "/api/settings")]
    [InlineData("POST", "/api/restart")]
    [InlineData("POST", "/api/browser-panel/link")]
    [InlineData("POST", "/api/browser-panel/forget")]
    [InlineData("GET", "/api/browser-panel")]
    [InlineData("POST", "/api/pair/claim")]
    [InlineData("POST", "/api/pair/start")]
    [InlineData("GET", "/api/bridge/stream")]
    [InlineData("POST", "/api/push/demo")]
    [InlineData("POST", "/api/notify")]
    [InlineData("GET", "/api/trackpad")]
    [InlineData("OPTIONS", "/api/state")]
    [InlineData("DELETE", "/api/state")]
    public void EverythingElseIsRefusedEvenWhenPaired(string method, string path) =>
        Assert.Equal(BrowserPanel.Access.Denied, BrowserPanel.Authorize(method, path, true, true));

    [Fact]
    public void StoreKeepsOnlyTheHashAndForgets()
    {
        var store = new BrowserPanel(_dir);
        var key = store.Add("iPad", 1000);
        Assert.NotNull(store.Find(key, 2000));
        Assert.Null(store.Find(key + "x", 2000));
        Assert.Null(store.Find(null, 2000));
        Assert.DoesNotContain(key, File.ReadAllText(Path.Combine(_dir, "browser-panel.json")));

        // a new instance reads the file: pairings survive a restart
        var again = new BrowserPanel(_dir);
        var id = again.Find(key, 3000);
        Assert.NotNull(id);
        Assert.Equal("iPad", again.NameOf(id!));
        Assert.True(again.Forget(id));
        Assert.Null(again.Find(key, 4000));
        Assert.Null(new BrowserPanel(_dir).Find(key, 5000));
    }

    [Fact]
    public void ForgetAllAndTheDeviceCap()
    {
        var store = new BrowserPanel(_dir);
        var first = store.Add("first", 1);
        for (var i = 0; i < BrowserPanel.MaxDevices; i++) store.Add("b" + i, 2 + i);
        Assert.Equal(BrowserPanel.MaxDevices, store.List().Length);
        Assert.Null(store.Find(first, 100)); // the oldest made room
        Assert.True(store.Forget(null));
        Assert.Empty(store.List());
        Assert.False(store.Forget(null));
    }

    [Fact]
    public void NamesAreCleaned()
    {
        var store = new BrowserPanel(_dir);
        var id = store.Find(store.Add("  i\u0007Pad " + new string('x', 80), 1), 2)!;
        var name = store.NameOf(id)!;
        Assert.StartsWith("iPad x", name);
        Assert.True(name.Length <= 40);
        Assert.DoesNotContain('\u0007', name);
        Assert.Equal("Browser", store.NameOf(store.Find(store.Add("", 3), 4)!));
    }

    [Theory]
    [InlineData("https://mac.tail1234.ts.net", "https://mac.tail1234.ts.net")]
    [InlineData(" https://mac.tail1234.ts.net/panel/?x=1 ", "https://mac.tail1234.ts.net")]
    [InlineData("https://mac.tail1234.ts.net:8443/", "https://mac.tail1234.ts.net:8443")]
    [InlineData("http://mac.tail1234.ts.net", null)]
    [InlineData("mac.tail1234.ts.net", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OnlyHttpsAddresses(string? given, string? expected) => Assert.Equal(expected, BrowserPanel.CleanUrl(given));

    [Fact]
    public void LinkAndCookie()
    {
        Assert.Equal("https://mac.ts.net/panel/?device=ipad&pair=a-b_c", BrowserPanel.Link("https://mac.ts.net/", "ipad", "a-b_c"));
        var cookie = BrowserPanel.CookieHeader("KEY");
        Assert.StartsWith("pb_panel=KEY;", cookie);
        Assert.Contains("HttpOnly", cookie);
        Assert.Contains("Secure", cookie);
        Assert.Contains("SameSite=Strict", cookie);
    }

    [Fact]
    public void CodesWorkOnce()
    {
        var store = new BrowserPanel(_dir);
        var (code, _, _) = store.Codes.Start(0);
        Assert.False(store.Codes.Claim("wrong", 1));
        Assert.True(store.Codes.Claim(code, 2));
        Assert.False(store.Codes.Claim(code, 3));
        var (late, _, _) = store.Codes.Start(10);
        Assert.False(store.Codes.Claim(late, 10 + PairingCodes.LifetimeMs + 1));
    }

    private (RequestGate Gate, BrowserPanel Store) Gate()
    {
        var configPath = Path.Combine(_dir, "config.json");
        File.WriteAllText(configPath, "{}");
        var store = new BrowserPanel(_dir);
        var gate = new RequestGate(8765, ["http://127.0.0.1:8765"], new UsbLink(8767, "unused"), null, 8770, store,
            new ConfigStore(configPath), _ => false, NullLogger.Instance);
        return (gate, store);
    }

    private static DefaultHttpContext Request(string method, string path, int port = 8770, string? cookie = null, bool header = true)
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.LocalPort = port;
        ctx.Request.Method = method;
        ctx.Request.Path = path;
        ctx.Request.Host = new HostString("mac.tail1234.ts.net");
        if (header) ctx.Request.Headers["X-PhoneBox-Panel"] = "1";
        if (cookie is not null) ctx.Request.Headers.Cookie = $"{BrowserPanel.CookieName}={cookie}";
        return ctx;
    }

    private static async Task<(int Status, bool Passed)> Run(RequestGate gate, HttpContext ctx)
    {
        var passed = false;
        await gate.InvokeAsync(ctx, () => { passed = true; return Task.CompletedTask; });
        return (ctx.Response.StatusCode, passed);
    }

    [Fact]
    public async Task GateOnTheBrowserPort()
    {
        var (gate, store) = Gate();
        var key = store.Add("iPad", 1);

        var panel = Request("GET", "/panel/index.html", header: false);
        Assert.True((await Run(gate, panel)).Passed);
        Assert.Equal("DENY", panel.Response.Headers["X-Frame-Options"].ToString()); // not framed by anyone here

        Assert.Equal((401, false), await Run(gate, Request("GET", "/api/state")));
        Assert.Equal((401, false), await Run(gate, Request("GET", "/api/state", cookie: "nope")));
        Assert.True((await Run(gate, Request("GET", "/api/state", cookie: key))).Passed);
        Assert.Equal((403, false), await Run(gate, Request("POST", "/api/run/x", cookie: key, header: false)));
        Assert.Equal((403, false), await Run(gate, Request("GET", "/api/settings", cookie: key)));
        Assert.Equal((403, false), await Run(gate, Request("POST", "/api/browser-panel/link", cookie: key)));

        store.Forget(null);
        Assert.Equal((401, false), await Run(gate, Request("GET", "/api/state", cookie: key)));
    }

    [Fact]
    public async Task TheLocalPortIsUnchanged()
    {
        var (gate, store) = Gate();
        var key = store.Add("iPad", 1);
        // a foreign Host on the local port is still refused, cookie or not (DNS rebinding)
        Assert.Equal((403, false), await Run(gate, Request("GET", "/api/state", port: 8765, cookie: key)));
        var local = Request("GET", "/panel/index.html", port: 8765, header: false);
        local.Request.Host = new HostString("127.0.0.1", 8765);
        Assert.True((await Run(gate, local)).Passed);
        Assert.Equal("SAMEORIGIN", local.Response.Headers["X-Frame-Options"].ToString()); // the live preview still frames it
    }
}
