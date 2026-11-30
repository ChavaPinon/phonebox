# Panel in a browser (iPad, no app)

Run the panel in a browser instead of the Android or iOS app: an iPad's Safari, added to the Home Screen, where it opens
full screen like an app. Nothing to build or sign, so nothing expires after seven days.

The agent opens a plain HTTP port on **127.0.0.1 only**. [Tailscale Serve](https://tailscale.com/kb/1312/serve) puts it
on your tailnet behind HTTPS with a real certificate, so the browser trusts it without warnings. Nothing on your Wi-Fi
reaches the port directly.

## Set up

1. Install [Tailscale](https://tailscale.com/download) on the computer and on the iPad, signed in to the same account.
   In the [admin console](https://login.tailscale.com/admin/dns), turn on **MagicDNS** and **HTTPS Certificates**.
2. Open PhoneBox settings (`http://127.0.0.1:8765`) › **General** › **Panel in a browser**, turn it on, **Save**
   and **Restart** the agent.
3. In a terminal on the computer, run the command the card shows (once; it survives restarts):

   ```sh
   tailscale serve --bg 8770
   ```

   It prints the address, such as `https://my-mac.tail1234.ts.net`. Paste it in **Address the browser opens** and
   **Save**.
4. Choose **Pair a browser** and scan the QR code with the iPad's camera (or send it the link).
5. Safari offers to add PhoneBox to the Home Screen: tap **Share › Add to Home Screen** and open PhoneBox from there.
   It pairs on its first start. (On an iPad, a Home Screen web app keeps its own cookies apart from Safari's, so pairing
   in Safari first would not carry over.) **Use it here in Safari instead** pairs the Safari tab.

The link works once, for five minutes. **Settings › Phones** lists the iPad as a device of its own (`?device=ipad`), so
it can get its own pages.

### Keep the screen on

iPadOS turns the screen off after the **Auto-Lock** time (Settings › Display & Brightness). Set it to **Never** while
the iPad stands on the desk, or use **Guided Access** (Settings › Accessibility) to keep PhoneBox in front.

## Live updates

The panel opens the agent's live stream (`/api/stream`, server-sent events), as the Android app does, so values update
as they change instead of once a second. It closes the stream while the panel is in the background and falls back to
polling whenever the stream is down.

## Security

- The port listens on 127.0.0.1 only; Tailscale Serve is the way in, and only devices on your tailnet reach it.
- Pairing trades a one-time code (128 random bits, five minutes, ten wrong tries) for a random key in an
  `HttpOnly; Secure; SameSite=Strict` cookie. The agent stores only the key's SHA-256 (`browser-panel.json` next to
  `config.json`, owner-only).
- On this port the panel's files need no key (they hold no data). Every API call needs the cookie and the same path
  allow-list as the phone over Wi-Fi; settings, pairing, webhooks and the phone bridge are refused.
- An API call must also carry the panel's `X-PhoneBox-Panel` header, which a foreign page cannot add without a CORS
  preflight this port never answers. Only the read-only images and the live stream (GETs that cannot carry a header)
  go without it, and those still need the cookie, which SameSite=Strict keeps off cross-site requests.
- **Unpair** one browser, or **Unpair all browsers**, in the same card; the next request from it gets the
  "not paired" screen.

## Limits

- No vibration (Safari has no Vibration API): Pomodoro and timers show and sound their end instead.
- Phone-only widgets (phone battery, battery care, dictation, trackpad, brightness) show their unavailable state.
- The panel runs while it is on screen; iPadOS suspends a web app in the background.
