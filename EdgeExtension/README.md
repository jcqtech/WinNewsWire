# Subscribe to Feed for Microsoft Edge

A Manifest V3 feed-discovery and subscription extension for Microsoft Edge.

## Install

1. Install the packaged Windows app (MSIX or Microsoft Store). Running an unpackaged
   executable alone does not register Windows protocol handlers.
2. In Edge, open `edge://extensions` and enable **Developer mode**.
3. Choose **Load unpacked** and select this `EdgeExtension` folder.
4. Pin **Subscribe to Feed in WinNewsWire** from Edge's Extensions menu.

No build, npm install, native messaging host, or changes to WinNewsWire are needed.
Only load extensions from sources you trust. This folder is an unpacked extension,
not a published Microsoft Edge Add-ons listing.

## Functionality

The extension reads advertised feed links and RSS-like links on HTTP/HTTPS pages,
downloads candidate feeds, and verifies RSS, Atom, or JSON Feed structure. A content
type, `.xml` filename, or advertised link alone is not enough to enable subscription.
Direct feed documents are supported. Relative links, document base URLs, alternate
formats, redirects, and feeds hosted on other domains are supported.

The toolbar is gray until a feed is confirmed; orange and a count badge indicate
confirmed feeds. Click **Subscribe to Feed** to choose one. If none has been found,
opening the chooser also checks the public page response and common feed locations
such as `/feed/`, `/rss`, `/rss.xml`, `/atom.xml`, and `/index.xml`. **Search again**
retries discovery. A site with no discoverable feed has no enabled subscription button.
Feed-directory pages and HTML error pages can supply feed links; those links are
checked before remaining guesses. An HTTP error response is never confirmed as a feed.
When no feed is found, the chooser also checks up to two advertised same-language
HTML alternatives, which can expose feeds on a publisher's regional site.

Long feed URLs are shortened to two visible lines. Hover to see the full URL, or
right-click and choose **Copy link address** to copy it in full. Clicking the URL
still selects that feed without navigating away from the chooser.

Only the selected, confirmed feed URL is sent as
`x-winnewswire-feed:https://example.com/feed.xml`. Edge may ask permission to open
WinNewsWire. Choose the account/folder and confirm the subscription in the app.

The original tab is not navigated or closed. A new tab initiates the external-app
handoff; Edge may leave that tab blank. The button is disabled for non-web addresses,
such as `edge:`, `file:`, and extension pages. Navigation clears the old page's
results, and a stale chooser cannot subscribe to an unconfirmed feed on a new page.

Right-click the extension and choose **Extension options** to select:

- **WinNewsWire** (default): use the app-specific `x-winnewswire-feed:` handler.
- **The system's default feed reader**: use `feed:` instead, honoring Windows'
  configured reader. Select the app for the **FEED** link type in Windows Default apps.

This mirrors Safari's reader preference. Edge stores its own setting locally; it
does not share NetNewsWire's macOS app-group defaults or change Windows defaults.
Subscription management, account selection, duplicate detection, and fetching future
articles remain the desktop reader's responsibility.

## How it works

- `background.js` / `feed-controller.js`: per-tab discovery, navigation cancellation,
  toolbar state, and confirmation-gated protocol handoff.
- `content.js` / `feed-document.js`: feed-link extraction and browser-native XML/JSON
  validation. Feed markup is parsed as data, never inserted into the UI or executed.
- `feed-discovery.js`: bounded downloads, redirects, deduplication, and fallback search.
- `feed-parser.html` / `feed-parser.js`: an offscreen DOM parser for the service worker.
- `popup.html` / `popup.js`: confirmed-feed chooser, retries, and user-facing errors.
- `theme.css`: shared popup/settings colors, buttons, and accessibility states.
- `feed-url.js`: URL validation and protocol wrapping without losing query strings,
  percent escapes, or fragments.
- `options.html` / `options.js`: persisted reader choice, usage help, and API errors.

Website host access is required to inspect feed links and validate cross-origin feeds.
The top-frame content script reads link metadata, not form fields or browsing history.
`activeTab` identifies the clicked page; `storage` persists only the reader preference;
`offscreen` provides DOM
parsing without opening a tab. No remote code or analytics is used. Feed requests
omit credentials, cookies, and referrers. Results are kept only in service-worker
memory and cleared when the tab navigates or closes. Feed URLs may contain private
query parameters; only the feed explicitly chosen by the user is handed to the reader.

Search and handoff errors are displayed in the chooser. A successful browser API
call is **not** proof that a desktop app opened: extensions cannot observe Windows'
handler selection, a canceled Edge prompt, or successful subscription. Install a
protocol-registered reader, approve Edge's prompt, and check its subscription dialog.
Enterprise policy may block external protocols. Feeds requiring browser login may
not be discoverable. Searches check at most 12 addresses, three at a time, with a
five-second request timeout, a 20-second total timeout, and a 2 MB response limit.
Malformed documents and DTD-based XML are rejected. No search can guarantee finding
every site's hidden or private feed. Reload existing tabs after updating the extension
to activate live metadata discovery; the chooser can still check their public HTML.

## Development

Run the dependency-free automated checks from the repository root:

```powershell
node --test .\EdgeExtension\tests\*.test.mjs
```

Icons are included. `icons/feed.svg` is the source for the orange, transparent
RSS toolbar glyph, with a gray inactive variant (`action.default_icon`).
`icons/extension.svg` is the separate
WinNewsWire artwork for installation and extension management (`icons`).
Edge requires raster extension icons, so the manifest uses PNGs rendered from
each SVG at the required sizes.
`icons/extension-300.png` is the separate 300x300 logo for store listings.
To regenerate them with an installed Microsoft Edge:

```powershell
node .\EdgeExtension\tools\generate-icons.mjs
```

The generator uses a temporary headless browser profile without changing your
normal profile. Set `EDGE_BINARY` if Edge is installed in a nonstandard location.

After edits, click **Reload** in `edge://extensions`.

The browser document and popup checks use an isolated headless Edge profile; no npm
dependencies are needed. For an end-to-end check, visit a page advertising multiple
feeds, a direct RSS/Atom/JSON feed, and a page without a feed. Verify orange/gray state,
feed selection, actual feed URLs in the reader, and navigation resetting the badge.
Try the default-reader setting, deny an external-app prompt, and confirm that neither
discovery nor cancellation adds a subscription by itself.

Create the store ZIP (runtime files only, with `manifest.json` at its root):

```powershell
.\EdgeExtension\tools\package.ps1
```

The versioned archive is written under `EdgeExtension\AppPackages`. An existing
archive is not overwritten. Website-access and offscreen-parsing permissions must
be disclosed in the store submission; after an update, Edge may ask users to approve
the new website permissions.
