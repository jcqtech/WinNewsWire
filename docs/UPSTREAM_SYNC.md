# NetNewsWire synchronization

Source repository: `https://github.com/Ranchero-Software/NetNewsWire`

Original port baseline: `fb086eb7684e9fdb90855c4e033a6beba4325c5e`.

For the user-facing changes since the November 11 Store package, see
[Changes since Store 1.2.0.0](CHANGES_SINCE_STORE_1.2.md) and its complete
Windows commit catalog.

Synchronized source tip: `43964754dcabd6b5eeaae9ea68ab20bd6bb2c8ce` (2026-11-29).
The inventory now contains **686 processed commits**: the previous 505 plus
181 newly reachable commits reviewed on 2026-11-30.

The commit inventory in [UPSTREAM_COMMITS.csv](UPSTREAM_COMMITS.csv) records
individual source commits, changed paths, disposition, and corresponding Windows
commits (semicolon-separated when a Windows adaptation needs a follow-up).
`Pending` means not fully incorporated; it must not be interpreted as a
platform-specific skip. A pending row with Windows commits is a partial port:
its notes identify the missing integration. Source commit IDs are also recorded in the
`NetNewsWire-Commit` trailer of each Windows port commit.
The newest 181 rows describe changes in the **working tree**; their
`WindowsCommit` cells are intentionally empty, not invented commit IDs.

## Incorporation checkpoint

The **fully incorporated watermark is now
`43964754dcabd6b5eeaae9ea68ab20bd6bb2c8ce`**.
Every inventoried ancestor between the original baseline and this watermark is
ported, covered, or explicitly skipped; there are no unresolved inventory entries.
This is a source-processing checkpoint, not a claim of complete application
parity. The subsequent [parity and regression review](PARITY_REVIEW.md) identifies
remaining product gaps, verified user exceptions, audit corrections and
performance/verification limits.

### 2026-11-30 update

The exact reviewed range is
`7908c801bf7c97fa7cca9ef78cf51b33fb853e6a..43964754dcabd6b5eeaae9ea68ab20bd6bb2c8ce`.
All **181** commits have individual applicability and implementation notes:
**74 Ported, 58 Covered, 49 Skipped**. This includes 17 merged-branch commits
that an ancestry-path-only listing would omit, notably the original Miniflux
implementation and Tiqoe work. Clean merges and combined conflict resolutions
were reviewed separately, without applying their constituent changes twice.

The failed NetNewsWire checkout was not repaired or overwritten. Its working
`HEAD` remains the previous watermark, with the pre-existing staged deletions.
Patches, final source and fixtures came from the fetched Git objects, avoiding
the Windows-invalid App Store screenshot names.

| Area | Windows translation |
|---|---|
| Miniflux | Native provider, not a Google Reader compatibility alias. Password and API-token sign-in, endpoint normalization, duplicate detection, version validation, setup/reconnect, immediate owned refresh, categories, subscriptions, OPML, article/status synchronization and `Mnfx` scripting identity. |
| Compatibility and recovery | Minimum server 2.0.49; native ID/batch-star endpoints from 2.3.2, with keyset paging and conditional bookmark toggles on older/unknown versions. Modern ID scans retry changing totals. Pending local changes win; recoverable HTTP failures, timeouts and malformed pending IDs do not block article downloads. Explicit cancellation still stops refresh. |
| Persistence | Host/port/path-scoped DPAPI credentials, atomic auth-mode replacement, old-scope cleanup, separate article/reconciliation checkpoints, five-minute clock skew, three-month initial/import history, and newest-first backfill capped at 250 entries in 50-entry chunks. Confirmed 404s delete status rows and cached identities. |
| Reader/media | Linked audio filenames; publisher-scoped Brett Terpstra, Blogger and Substack duplicate-image handling. The changed enclosure suite retains all 17 upstream functions and their original examples. |
| Themes | Tiqoe media layout, typography, TechCrunch and ebook-reader fixes; caption-link styling in Default, Gray, Plum and Verdana Revival. Changed bundles match the fetched source apart from whitespace normalization. |
| Windows integration | Theme-folder/gallery commands, accurate credential-storage wording and native service links, the upstream contributor credit list, WebView2 inspection through F12, and explicit marking of a double-clicked article as read without delaying browser launch for storage. Existing single-footer/chrome/input exceptions remain. |
| Refresh/diagnostics | Reddit feeds are retained but skipped by local/OneDrive refresh with an activity reason. Thumbnail downloads log their full lifecycle and capture feed/title context before worker processing. |

Native execution found an integration issue that source-only theme copying
would miss: Windows' late reader cleanup removed the new theme's inline font
sizes. The trusted reader bootstrap registers before theme `DOMContentLoaded`
handlers. Unlike upstream's inline CSS, Windows themes can use linked
stylesheets: cleanup now waits for them before inspecting computed styles.
The trusted host also completes deferred cleanup when disabled document
scripting suppresses DOM callbacks. Processing remains restricted to the
reader's top-level document; canonical theme assets are unchanged.

The Opus review additionally corrected partial category undo: category-creation
errors still propagate, but individual feed failures are logged as failed
restore activities without invalidating the already restored category. Structure
refresh uses category dictionaries and per-folder set differences, leaves
unchanged snapshots alone, and batches new/deleted feed settings rather than
issuing a synchronous SQLite commit per property. The existing OPML/reopen
settings-hydration mechanism is shared rather than duplicated.

The [test-function ledger](UPSTREAM_TESTS_2026_11.csv) maps **all 42 current
functions in changed upstream test files** one-to-one: 20 Account/Miniflux,
17 enclosure, one status-deletion and four retained Web tests. It separately
records 33 historical renamed/consolidated/retired functions. All 11 Miniflux
JSON fixtures match the upstream blob bytes; retired helper tests are not
counted as missing current tests. Windows-only reliability cases are additional,
not substitutes for upstream assertions.

The actual WinUI app was exercised with isolated profiles and a controlled
HTTP Miniflux server, including both auth modes, invalid credentials, automatic
refresh, read/star round trips, category/feed mutations, delete/undo, OPML and
credential changes. A fresh app process recovered its protected token,
subscriptions and statuses and rendered the cached article without the server.
Native checks also verified all five Tiqoe text sizes, caption links, gallery
commands and an already-selected, explicitly unread row double-clicked from an
inactive window. The status-storage gate is held during browser launch so that
selection side effects and a fast database cannot mask the implementation.
Detailed results and the
pre-existing broad-probe failures are recorded in [TEST_AUDIT.md](TEST_AUDIT.md).

CloudKit remains the previously approved Windows exclusion. The CloudKit
availability change does not remove the separate OneDrive folder requirement.
Apple release versions/appcasts/screenshots do not change the Windows package
version, and iOS-only navigation/hinge/glass-sheet fixes do not replace the
existing desktop controls.

### Previous checkpoint

At the previous checkpoint, the latest individually committed source change was
`7908c801bf7c97fa7cca9ef78cf51b33fb853e6a`, ported in Windows commit `2c18f30`:
connected metered networks allow thumbnails while background icon revalidation
remains constrained. Other completed ports include magnet
links, MacRumors/FreshRSS/Rust reader fixes, raw-text scanning and entity decoding,
footnote positioning, lazy iframes, Plum/Gray themes, and theme-specific reader-icon
grayscale. The default theme now has text-size-aware line lengths and upstream
color, caption, icon, monospace-font, and link-styling refinements, adapted to Windows.

Media RSS is parsed in RSS/Atom, including dimensions, media types, durations,
descriptions, artwork, author Gravatars, rendition selection, and feed-image
filtering. Ordered attachments are stored as article-scoped JSON, with a migration
from the old Windows normalized tables. Reader rendering includes audio/video/image
enclosures, privacy-enhanced YouTube embeds, primary video/audio/image placement,
and legacy-theme enclosure placement. It suppresses resized-image duplicates,
upgrades Flickr body images, normalizes Engadget size prefixes, and avoids stills
of already embedded YouTube videos. Modern templates are selected through
`template7.3.html`, including the shipped Plum and Gray templates.
Separate thumbnail URLs now survive parsing, article equality,
database migration, and cold-cache reads. Feedbin, Feedly, NewsBlur, and Reader API
media metadata is incorporated, including NewsBlur's ordered secure-image mapping.
RSS and Atom now route Media RSS thumbnails to that separate field while keeping
iTunes full artwork independent.

Other ports include feed-title OPML autosave, feed/theme protocol links, and
consistent successful-refresh completion dates. Windows-specific shared adapters
preserve attachment order, dimensions/media types, and thumbnail metadata.
Attachment-clearing updates have regression coverage. Plain text now renders
with paragraphs, line breaks, escaping, and explicit web/mail links. The Windows
detector also recognizes bare domains, `www` links, and email addresses, including
Unicode and punycode hosts, while preserving their displayed text and rejecting
partial malformed addresses and unsupported schemes.

HTML image discovery now has the final upstream lazy-source priority, significant
image filtering, ordered unique candidates, CSS/hidden-image handling, and
bandwidth-aware responsive-image selection. It rejects tracking pixels, sharing
buttons, avatars, and decorative strips. The finder selects candidates by
thumbnail mode and discovers HTML images off WinUI. It caches up to three ordered
HTML candidates plus negative results in memory, not in the database. The obsolete
article-thumbnail table is dropped, including during legacy Windows metadata
migration. Failed URLs fall through to the next candidate. Cache resets and
new finder instances parse current HTML again. Parsed results are retained until
explicit cache cleanup; the earlier 50,000-article
HTML-cache threshold is removed. Chosen URLs remain bounded separately per mode.
Small mode tries the provided thumbnail first. Large mode tries provided full
images and significant attachments, then HTML images, and the provided thumbnail
last, avoiding enlarged square Blogger crops when a full image is available.
Relative images share the reader's article-link, feed-homepage, then feed-URL
base rules, stripping fragments and ignoring unrelated external links. Windows
captures feed metadata on the UI thread before worker discovery; extracted
content and rendering-only URL rewrites retain their separate behavior.
Ordinary HTML attribute lookups now use bounded stack UTF-8 scratch memory and
indexed traversal, avoiding both byte-array and boxed-enumerator allocations;
long and non-ASCII names retain the full UTF-8 fallback.
Contentless articles retain negative in-memory HTML results until the next cache
reset, avoiding repeated parsing checks.
Chosen URLs, including negative selections, are cached by article ID and image
fields per thumbnail mode, bounded to 50,000 entries per mode. Only raw image
links and ordered value-equal attachments are retained, never the article/HTML.
Replacing an article reuses the choice unless its image fields change.
Failure notifications invalidate both
modes first and carry only affected article IDs, allowing native rows to refresh
without relying on stale per-view URL snapshots. New parsed results invalidate
dependent choices too; clearing HTML results also clears chosen URLs.
The existing Windows article-fetch preparation step now awaits all missing HTML
parsing before publishing rows. There is no database-readiness handshake,
first-1,000 cutoff, parsing batch or metadata-availability notification.
Generation checks reject superseded loads, and selection reconciliation after
the await preserves intervening user changes. URL cache misses also parse HTML,
on the Windows service's worker path, so later layout changes and failed provided
sources resolve immediately without another discovery pass.
Tracked operations remain cancellation-aware and drained at shutdown.
Disabling thumbnails and changing modes retain HTML choices and decoded pixels.
Windows low-memory cleanup clears both; iOS background notifications are not
reproduced as unrelated Windows window-deactivation behavior.
Standard timeline rows now display
small thumbnails with local HTML discovery, persisted-failure notifications,
automatic candidate fallback, and visible-only image downloads. Recycled
views reject stale/canceled results and release their image references; models
do not retain a decoded bitmap for every offscreen article. Visible downloads
wait until native layout has settled. Column layout remains thumbnail-free.
Large mode now has a persisted app-wide preference and localized checked View
command, with UI-dispatched updates in other windows and no loss of selection.
Its initial responsive layout was ported separately, then refined to a fixed
180-logical-pixel height aligned with the feed icon (or text without an icon).
Both timeline modes fit their decoded image with transparent letterboxes.
Small thumbnails are now worker-decoded squares: the shorter side is at most
256 pixels without upscaling, with centered horizontal cropping and bottom-only
vertical cropping after EXIF rotation. The cache retains only the cropped bitmap
rows; readers and icons still share original full-size source bytes. Large
thumbnails retain complete-image sizing and the fixed row height.
The reusable view now shows a faint system-themed fill only while unloaded,
restores it on recycling, and rounds the fitted image itself rather than its
larger slot. Source arrival and native image loading invalidate measurement.
Whole-point aspect-fit geometry centers landscape and portrait frames.
Native icon backdrops use the same subtle platform palette with source-over
compositing instead of opaque light/dark grays. Permanent failures refresh
only matching rows; visible download admission waits for native layout to settle.
Shared **Small / Large / None** settings now replace the initial large-mode
boolean. The localized View submenu and native Preferences picker stay in sync
across windows. Hidden mode stops new discovery/download admission and retains
compact rows; switching modes restores the selected row to view. Windows retains
existing explicit thumbnail choices, including the earlier Windows boolean
preference, until the user explicitly picks a new mode. New preferences default
to None; unknown display values are logged and also hide thumbnails.
Preference-save failures restore the picker and display the error.
Shared **Automatic / Always / Never** feed-icon settings now have a native
Preferences picker and localized Automatic explanation. Automatic shows icons
for mixed containers, or single feeds whose articles include both a byline and
an author avatar (not necessarily on the same article). Standard rows follow
the choice; columns retain feed icons. Coalesced realized-row updates and
thumbnail geometry respect hidden icons without changing selection.
Shared thumbnail availability now fills idle matching visible placeholders
after another consumer downloads their images. Active/unrelated requests and
already displayed images are left alone. UIKit-only preview collections,
their assets/headings, and Swift access-control corrections are assessed
separately rather than reproduced in Windows Preferences.
Reader images matching the selected timeline source now use the same original
bytes through the trusted Windows HTTPS resource origin. Attribute insertion
preserves publisher markup. Metadata discovery runs off the UI thread, and
stale-navigation/shutdown checks protect asynchronous responses. Unavailable
local images fall back once to their original URL in the isolated reader world,
without enabling publisher scripts. None mode leaves reader images remote.
Routed URLs now carry an HMAC-SHA256 signature under a random, process-only
256-bit key. Exact parameter checks and constant-time authentication reject
unsigned or altered URLs before the shared source downloader is called, so
publisher markup cannot use this resource to request arbitrary cache downloads.
Only generated routes are authorized; original remote fallback remains separate.
Windows has no UIKit full-screen image viewer or its timeline-image click flag.
Routing is confined to WebView navigation; shared render/export HTML stays
portable. Selected HTML restores original image URLs in an inert copy document,
retaining absolute links without starting restored-image downloads.

Thumbnail downloading now shares the existing icon resource pipeline without
duplicating its migration, coalescing, backoff, activity, and shutdown behavior.
The new shared `DownloadedImages` cache coalesces reads/downloads across feed
icons, reader images and both thumbnail sizes. It stores original full-size encoded
bytes, including animation, per URL without a second raw HTTP-body cache. Native thumbnails decode
those bytes directly at up to 256 pixels on the small square's shorter side or
1200 pixels on the large image's longer side, respect EXIF orientation, and retain no
per-size encoded thumbnail copies. Scaled icon/favicon representations persist
by size and encoding, avoiding repeated resizing after memory eviction or service
recreation. After their atomic write, the larger original is deleted; a failed
write keeps it. Unchanged small images do not create duplicate sidecars.
Scaled-only icons survive startup cleanup, and corrupt copies refetch their
source without poisoning the URL. Native paths identify the actual retained file.
Full-size readers can fetch the original again without losing icon classification
or deleting a displayed scaled file. Changed revalidations invalidate every
size/encoding sidecar under the shared disk gate before notification. Identical
HTTP 200 results compare against retained scaled pixels when no original remains,
preserving file dates, validators and notification silence.
Path-changing replacements update matching native rows/sidebar items and change
the selected reader icon resource identity without navigating the document.
Derived copies follow source eviction/orphan cleanup and do not count toward
the upstream original-source byte budget.
A shared four-slot cancellation-safe LIFO
scheduler limits thumbnail network requests, with at most two per IDN host.
Release skips saturated hosts while preserving newest eligible work.
Immediate readers bypass but count toward both limits.
Cached images remain available
offline; new downloads honor connectivity and Windows connection cost.
Native decoding has its own independent four-active/60-waiting queue, with
URL/mode coalescing, explicit reprioritization and transient overflow. Downloading precedes
decode admission, and shutdown cancels and drains both waiting and active work.
At most 60 requests wait, newest-first; overflow drops the oldest request as
transient without poisoning its URL or imposing a retry backoff. Successful
thumbnail downloads no longer create activity entries or displace refresh/sync
history; failures retain their article title, URL and error. Background
icon checks bypass thumbnail slots so full thumbnail queues do not block them.
Offscreen thumbnail prefetching and priority tiers have been removed by their
later upstream commits. Only visible rows request image bytes; HTML metadata
discovery still includes offscreen articles. A settled-layout viewport relay
handles recycled WinUI templates whose Loaded event precedes visible-index updates.
Queued sources and decodes move to the newest end when matching visible rows
request them again, including coalesced work. After waiting,
downloads recheck cooldown and the current network/connection-cost policy,
except when a reader explicitly starts the shared source immediately.
Visible rows reuse their already resolved URL during loading; failed candidates
still trigger fresh lookup and fallback rather than freezing a bad choice.
Full-size readers also start an already queued source immediately without
duplicating it. Normal thumbnail work waits until temporary oversubscription
falls below the usual limit. Connectivity and Windows connection-cost recovery
notifications dispatch to UI and retry only settled empty visible placeholders;
active requests and displayed pixels are retained. Native observers detach at
shutdown.
New limited timeline downloads above 25 MiB are rejected before decoding or
saving. The exact boundary is allowed, and already-cached large sources remain
usable. Rejection marks thumbnail-only lifetime unsuitability rather than
blocking reader/icon access for five days. Shared work becomes unlimited when
a reader joins; a caller arriving just after rejection retries safely. The
independent pre-existing 64-MiB transport safety limit remains.
The obsolete Energy Saver prefetch restriction has been removed. The final port
allows thumbnail downloads on connected metered, roaming, or constrained
connections. Background icon revalidation still requires an unrestricted
connection; offline requests remain blocked and cached images remain usable.
Source pixel dimensions, last access, ETag, Last-Modified and icon classification
are persisted. First use as an icon promotes a thumbnail source before the daily
access throttle, including shared in-flight downloads; later source replacements
cannot demote it. Older Windows schemas and imports default missing flags safely.
Unused failure status codes, feed-icon timestamps and stored byte counts are
removed, including from existing Windows NOT NULL schemas and legacy imports.
Failure records are pruned after their five-day retry lifetime, not 33 days.
Known unsuitable thumbnails are skipped using those dimensions,
independently of transient download failures or their expiry. Native decoding
still checks dimensions; unreadable thumbnails are excluded for that finder's
lifetime without suppressing otherwise usable feed icons. Nonempty unreadable
HTTP-200 sources now receive a timed 37-minute retry in the shared source
downloader, without a persisted five-day
failure. Candidate fallback receives the transient decoding verdict.
Network notifications reset decoding exclusions and chosen URL caches, enabling
the same article instance to retry. A failed declared or persisted feed icon
falls back to homepage metadata within the same awaited request, including
URL-only transient failures. Declared feed icon URLs remain in feed metadata;
only homepage-discovered URLs are saved in the independent icon mapping.
Warm representations and stored sources remain readable during retry cooldowns.
Feeds awaiting their declared icon retry when connectivity returns or an ordinary
read follows cooldown. A recovered image replaces the homepage fallback only on
timeline rows whose current feed metadata still matches, dispatched on WinUI.
Older in-flight homepage results cannot overwrite an already recovered icon.
Recovery operations drain and connectivity observers detach at shutdown.
Favicons share the same disk source and conditional-update policy, retaining
only their small display representation in memory. Windows repairs missing
display paths through the shared downloader without replacing full-size source
bytes with a small icon. Activity details identify the homepage. Favicon
searches persist their URL only after a successful image load; an exhausted
explicit candidate list records no favicon only if no candidate failed
transiently. Unavailable homepage metadata does not record an empty search.
A saved favicon that returns non-image data starts a fresh homepage search.
The old mapping survives an unsuccessful search, including captive portals,
and is replaced only after another candidate loads.
Homepage metadata already parses on its owned worker; non-YouTube pages now
stop scanning at the body rather than allocating discarded body tags.
Redirects to other hosts are logged and cannot replace real-site metadata.
Apex/www aliases and same-host scheme/path changes remain valid; stale metadata
retains its original success date after a rejected redirect. The cross-host check
now applies only to initially HTTP requests, allowing HTTPS homepage migrations
to supply fresh metadata under the original key.
Saved homepage icons stay visible while owned checks load a different advertised
icon. Successful replacements update only matching current native rows; failed
checks retain the old mapping. Saved favicons similarly check only candidates
ahead of the saved one and notify current consumers after a successful replacement,
without waiting for another lookup. Overlapping checks retain the newest metadata.
Metadata refreshes recheck feeds with no homepage icon, preserving declared-icon
precedence and the newest refresh if an earlier download is still pending.
Failed declared icons use an available saved homepage image before metadata;
failed declared favicons continue to homepage candidates within the same request.
Connectivity recovery retries eligible transient favicon URLs/searches with
deduplicated, shutdown-owned operations, preserving server retry deadlines.
The cancellable native view queue updates matching sidebar rows and recomputes
timeline precedence, retaining healthy declared icons instead of replacing them
with recovered favicons. Delayed lookups cannot undo a newer dispatched result.
Windows now observes icon/favicon/homepage settings for current account feeds,
detaches removed feeds and window observers, and refreshes existing consumers
through its cancellable view queue. Both sidebar and timeline now resolve declared
icon, homepage icon, then favicon through one owned asynchronous policy, stopping
before lower-precedence sources while an earlier source loads or succeeds.
Old images remain until replacements arrive; already-warm replacements update
without network or a later article refresh. Recovery uses the same policy.
Favicon and feed-icon consumers now share one URL-keyed representation cache
and in-flight load/scale task, retaining per-request activity ownership.
Different feeds already shared that work; no per-Feed decode-task cache is needed.
Discovered icons and dated no-icon verdicts are now stored by normalized homepage,
not feed. Feeds sharing a homepage reuse its mapping and receive replacement
notifications. Changing a feed's homepage cannot reuse the previous site's mapping.
Old feed-keyed mappings are dropped and rediscovered without deleting downloaded
sources. Unavailable metadata never establishes absence; a real no-icon verdict
expires after five days or is reconsidered when fresh metadata arrives.
Queued duplicate metadata notices and delayed initial image writes cannot undo a
newer homepage replacement. The unused raw-byte SingleFaviconDownloader is removed;
declared favicons no longer overwrite another feed's shared homepage mapping.
Retired favicon
folders, including the former SHA1 cache, are removed once on upgrade; they are
no longer imported or periodically purged. Windows retains native decoder
failure reporting instead of the Apple-specific unreadable-data fallback.
Retired Images/FeedIcons/favicon folders are removed once,
retaining atomic preference markers. The independent resizing purge and periodic
legacy mapping flush are removed; completed retirement never repeats deletion
because of an obsolete date/marker. Shared sources now use the upstream desktop disk
budget instead of periodic folder purges: startup pruning removes least-recently
used non-icon sources until their actual original-file lengths total at most 300 MiB.
Replaced or truncated files use their current disk sizes; missing recent files
count zero, and derived sidecars remain outside the original-source budget.
Downloads may exceed that budget
until the next launch. Soft/hard thresholds, the 80-percent target, the three-day
use exemption and recurring passes are removed. One-minute save and active-work
protection remain. Startup also reconciles orphan files/records.
Icons stay outside the byte budget and expire only when unused for more than
180 days, with the same in-use and recent-file protection. Their sidecars expire
with their originals; thumbnails cannot push icons out of the cache.
Failed folder listing, including a missing
folder, is reported and aborts cleanup without deleting metadata. Database usage
query failures already propagate before any deletion. Disk hits update access
dates at most daily. Source disk
reads/saves and pruning are serialized without serializing network downloads.
Warm icon/favicon and decoded thumbnail hits now update the same daily access
accounting, without decoding or downloading again. Warm icons also schedule due
validation; decoded thumbnails do not. Tracked, canceled/drained metadata touches
share the disk gate without recursively acquiring it. The session throttle is
bounded to 10,000 URLs; clearing it never removes persisted usage or image data.
HTTP-200 icon revalidation with identical bytes advances only the next-check
deadline, preserving file dates, derived copies, validators and displayed images.
Retired-folder deletion runs on a worker through tracked startup, retains its
completion markers/error reporting, and drains before shutdown completes.
Eviction also protects actual pending reads/downloads and active
conditional revalidations, including work that outlives individual canceled
waiters. Protection ends on completion so old sources can be removed later.
Due icon reads now return cached bytes immediately and revalidate their source
in tracked background work, using ETag/Last-Modified independently of the limited
thumbnail scheduler. Thumbnail reads do not initiate checks. Validator-backed checks use
an eight-day default and clamp server max-age to 3-30 days; sources without
validators wait 30 days. The final selected interval receives plus-or-minus
20-percent jitter to spread server checks. Windows reuses its connectivity/connection-cost policy.
Checks also respect existing URL/host cooldowns without advancing skipped
next-check dates, and transient responses publish shared retry delays.
304 responses retain the source and validators; invalid/failed replacements do
not poison a valid cached copy. Background checks cancel and drain on shutdown.
Existing metadata databases gain the validation-date column through a migration.
ETag and Last-Modified requests now bypass both the response cache and URL-only
request coalescing. Their responses never replace the ordinary cached body,
preventing bodyless 304 responses from reaching unrelated image consumers.
The existing Windows binary cache already performs atomic replacement.

Validated replacements now notify consumers after the new source is saved.
Feed-icon and favicon representations are rebuilt, including icons already
evicted from memory, after older pending decodes finish. Refresh work is tracked,
reported on failure, canceled and drained with the service. Each window dispatches
updates to matching timeline/sidebar rows; revisioned references bypass native
image caching only after a replacement. Ready reader-header icons also receive
new source revisions without changing article HTML or navigating the document.
Raw filesystem paths remain unchanged. Notifications preceding initial binding
are remembered so a late-bound row cannot revive cached old pixels. Windows has
no separate author-avatar cache corresponding to the Apple avatar invalidation
and cache-precedence changes.

Transient source failures now use fixed 37-minute per-URL retry waits.
Only HTTP 429, 503 or no response also pause the entire host;
other transient responses and non-image successes affect only their URL.
Overlapping failures choose the later of the existing deadline and a new wait.
HTTP 408 and 429 are transient, not five-day
failures. A longer valid server `Retry-After` in seconds takes precedence, even
beyond 37 minutes; unrepresentable intervals are reported and ignored.
Disk hits and unrelated hosts remain usable. Only a real non-transient network
response clears a host pause. Connectivity changes reset automatic URL/host
backoff and short hints; only deadlines more than 37 minutes in the future survive.
Admission rechecks cooldowns after
waiting for a thumbnail slot. Local source-write failures also log and use
transient URL-only backoff without recording absent sources or favicon mappings;
cancellation still propagates.
Nonempty unreadable HTTP-200 sources are transient, allowing captive-portal
recovery after the cooldown instead of a five-day or session-long exclusion.
Unreadable revalidations preserve the good original and validators but reschedule
the next check; empty successes remain permanent failures. Windows requires a
native-decodable source rather than trusting an SVG MIME label alone.

Image metadata now lives in `Images.db` using opt-in SQLite WAL mode; other
database queues retain their existing DELETE default. Checked TRUNCATE checkpoints
replace image VACUUM maintenance and explicitly report busy readers. Migration
imports the original three legacy tables and optional Windows thumbnail/source
records in one transaction, preserves destination overrides and recovers legacy
WAL snapshots. The destination is checkpointed before removing `ImageMetadata.db`
and its sidecars. Unlike upstream's discard-on-error policy, import failures roll
back, retain the legacy database and propagate for retry. Account statistics now
include each account database's WAL/shared-memory sidecars.

The WinUI thumbnail service initializes and decodes on workers, creates native
presentation sources and availability notifications on the UI dispatcher, and
bounds decoded images by URL/mode to 128 MiB, accounting actual bitmap stride.
Memory pressure clears the caches, and shutdown drains work before closing the
metadata database. The native thumbnail control supports whole-image fitting,
rounded clipping, themed placeholders, and recycling to an empty image.
Memory pressure also clears finder HTML and chosen URL caches without
cold-initializing its backend. Native Large images now decode to the fixed
180-logical-pixel displayed height at Windows display scale, while retaining the
1200-pixel longest-side cap. Oriented dimensions constrain rotation correctly;
landscape, rotated, wide and portrait native fixtures verify actual sizes.
Native decoding now selects the first largest-dimension frame before both
significance checks and decoding, rather than validating a large frame but
decoding a tiny first frame. Unreadable frame headers are reported and skipped;
EXIF orientation remains applied to the selected frame.

Native WIC scaling now encodes resized representations as PNG, removing the
temporary JPEG quality/alpha-format-selection API. Existing size-Png sidecar
names remain compatible. Small single-frame
images keep their original bytes. Header-only largest-frame dimensions avoid a
full managed pixel-buffer allocation. Development-only thumbnail cache folders
are no longer deletion targets; shipped legacy Windows favicon storage remains
part of the one-time retirement. Current Activity recognizes thumbnail URLs.

Timeline navigation now measures the viewport below pinned toolbar and column
headings. Rows above it scroll minimally; rows below it are centered. Adjacent-row
context is revealed only when the selected row did not already need scrolling.
Virtualized rows and template changes are handled after layout, and obsolete
requests are canceled during selection changes and shutdown. Sidebar unread
badges already use native constrained WinUI layout rather than cached row widths.

The desktop status bar now includes subscription commands, count-mode cycling,
the latest successful refresh among active accounts, theme selection, full-link
Copy, shared visibility settings, and a pane-aligned resize grip. Refresh actions
respect active account sessions. Clicking progress opens Current Activity rather
than changing the saved count mode. Local RSS completion dates are now persisted,
including empty/successful refreshes, but not canceled refreshes.
Midnight, clock, locale, time-zone, and resume updates use the UI dispatcher;
timers and native message hooks are released during shutdown.

Preferences and About share an accessible, native copyable version label.
Its context-menu command copies the complete label without requiring selection.

The inventory has **271 Ported, 99 Covered, 135 Skipped, and 0 Pending**
source commits, backed by **295 source-attributed Windows commits**, including
source-specific corrections from the post-sync review.
The earlier partial primary-image/media rows are now complete. Skips have
specific reasons: independent Apple releases/appcasts/versioning, Xcode/Swift
toolchain adjustments, deletion of unused Apple asset-catalog resources, and
Swift-only lock substitutions and database-wrapper simplification, and
iOS 18 deployment-target/older-UIKit compatibility cleanup, Apple app-group
preference migration, Swift defaults organization, Safari extension identities,
and UIKit-only contextual-preview behavior. The FreshRSS merge resolution was
reviewed separately: Windows retains the corrected feed/extracted-content paths
without reproducing the intermediate Swift shadowing/build error.
These counts describe commit dispositions, not a percentage of product parity.
The temporary true Mac hidden-separator default and its immediate reversal are
not reproduced in Windows. Native row separators now have a persisted preference,
suppress final and selected rows, and update after insertions/removals. Column
layout independently retains the thin gray dividers explicitly requested for
Windows; the audit corrected their accidental removal. The case-insensitive XML lookup rename is ported
with unchanged parser behavior. Apple's Swift/Foundation beta Date-comparison
workaround is skipped, preserving Windows' safe inclusive timestamp boundaries.
Reviewed cache-specific platform adaptations retain the Windows binary-cache
semaphore: atomic replacement alone does not prevent Windows file-sharing errors
while managed reads are open. Foundation's `Data(mappedIfSafe:)` has no direct
zero-copy equivalent in the existing managed `byte[]` decoder API; mapping and
then copying would not deliver its reclaimable-page optimization, so no
ineffective mapping or unrelated unmanaged ownership rewrite was introduced.
The 64-MiB decoded-cache reduction is iOS-only; desktop Windows retains the
upstream desktop 128-MiB policy.

WinUI's native scroll anchoring preserves the top visible article and pixel
offset while preceding large-thumbnail rows shrink and grow; the actual timeline
probe verifies both directions. Search results reuse the same timeline and read
current shared display settings, avoiding the separate AppKit search controller's
stale pre-view-load snapshot.

Appearance and Timeline have separate native settings panes. Application
appearance, sidebar icon/text size and smart-feed visibility, timeline icon/text
size, shared title/preview line limits, full titles, read fading, separators and
byline placement are persisted and updated live. Full titles are capped at 12
lines; titleless full-title entries use four preview lines. Byline/date placement
defaults above the title, spans small thumbnails and preserves explicit user
choices. Native rows measure independently and reserve the full small-thumbnail
height; replacement rows retry image loading after visible indices settle.

Grayscale feed icons use shared file-based native variants with off-UI version
checks, conversion and luminance measurement. Local view-notification counters
are not treated as global file versions. Sidebar, timeline and reader icons update without changing
source revisions or reloading the reading document; thumbnails and original files
retain color. Automatic memory-pressure purges are removed, while explicit
cleanup and independent thumbnail memory bounds remain. Confirmed sidebar
deletion revalidates live identities, handles reordered or vanished rows, and
selects a surviving row rather than a removed folder's child.

Attribution correction: Windows commit `dd3c573` records an erroneous source
trailer, `9b103e929b3580ed0f9fef2de4a9d7303992ebfa`. The correct FreshRSS source is
`9b103e929c2aae6dbb8b2601bd72036d3981cefe`, as recorded in the inventory.
The historical Windows commit has not been rewritten. The implementation also
covers the related renderer cleanup in `7ad27dc8017c4e564814051b3314d1d48a1ba6df`.

## Verification at this checkpoint

The current shared application suite passes **541 tests**, and the native Windows
image suite passes **43 tests**. Both regular and Probe x64 builds pass. Focused
native checks cover application/sidebar/timeline preferences, real text and image
geometry, cross-account row heights, grayscale pixels and actual reader response
bytes, unchanged reader state, deletion during sidebar changes, and the final
network policy. New behavior has original-production negative controls; new APIs
use explicitly identified signature/input-boundary adapters where necessary.
The 2026-11-14 follow-up ran the full backend solution with **2,462 passed, no failures
or skips**. The pre-existing contradictory default-profile fixture is fixed
without weakening data protection. The audit fixed four introduced regressions and
compared the current reader with an isolated pre-sync build. Native foreground
input could not be certified. A traced network-initializer startup block is now
fixed; recurring native WinUI/DXGI pauses are still unresolved, including with
the installed production runtime. The performance gate now enforces a 100 ms
queued-dispatch budget. iCloud/CloudKit is an accepted Windows exclusion.
See [PARITY_REVIEW.md](PARITY_REVIEW.md); passing structural checks are not a
claim of lag-free scrolling. Historical verification details and baseline
failures follow.

The current image suite passes **287 tests** after memory-only/fetch-time HTML
discovery and Large-mode HTML-before-thumbnail selection, in addition to
visible-only loading, priority-free queues, fixed retry dates, actual-file-size
launch pruning, schema upgrades, icon recovery and saved-favicon rediscovery.
Three metadata-schema/expiry controls, six disk-size/schema controls, both declared
mapping controls, four default-preference controls, four immediate-fallback controls,
and both saved-favicon rediscovery controls fail their previous implementations.
Automatic own-icon recovery fails on the pristine backend, and the focused
`--feed-icon-recovery` fixture fails without the native UI subscription/path update.
The held-fallback race separately fails before its race guard. Restored native
recovery passes actual pixel replacement, UI dispatch and unrelated-row preservation;
both x64 configurations build warning-free. All five focused preference tests pass.
Eight icon-classification/budget controls fail pristine production, including
old-schema upgrades, same-day promotion and coalesced consumers; restored image
tests pass and the Windows build is warning-free. Both unchanged-HTTP-200 controls
fail without byte comparison, while the 304 control remains unchanged.
The metadata body-scanning allocation control fails pristine parsing with over
2 MiB of discarded body allocations; all **538 parser tests** pass after stopping
at body. Both cross-host redirect controls fail pristine metadata handling with
three unchanged same-host controls. The later HTTP-only guard has three pristine
HTTPS-migration failures and two unchanged HTTP-portal controls; all **36 metadata
tests** passed after restoration; the metadata suite now has **37 passing tests**
including the nonblocking lookup deduplication control.
The six homepage/favicon recovery ports add 18 focused cases that fail pristine
production, with only an event-signature adapter needed for the new favicon
notification API. Both native observer negative controls leave the actual image
stale; restored `--feed-icon-recovery` and `--favicon-recovery` probes pass,
including homepage replacement, sidebar recovery, retained preferred timeline
icons, UI dispatch, unrelated rows and drained shutdown. Both x64 configurations
build without warnings.
All three `--feed-image-settings` native cases fail with the original window
model plus a probe-only signature adapter, then pass after restoration with
no added network requests. Both mixed favicon/feed-icon identity controls fail
with separate representation caches; the eight-feed control passes unchanged.
After consolidation all three recovery/settings selectors pass and both x64
builds remain warning-free.
Seven homepage-keyed schema/sharing/absence controls fail pristine production
with signature-only API adapters. A separate delayed-initial-write control fails
without its guard. Three favicon replacement/mapping-isolation controls also fail
pristine production. Restored native recovery/settings selectors pass; the shared
test project and both Windows configurations build without warnings.
Unified sidebar/timeline precedence has four native negative controls: the
pristine model replaces a healthy sidebar icon during favicon recovery and fails
all three cold-lower-source settings cases. Operation barriers prevent
success-shaped early exits. Restored recovery/settings selectors pass, along with
three backend precedence controls. The focused `--thumbnail-cache-retention`
selector detects original disable-time cache clearing, then passes mode changes
and explicit memory-pressure cleanup after restoration.
Scaled-only icon storage has 11 failing pristine-production controls using only
an API-signature adapter. Four separate comparison-only negatives prove unchanged
HTTP 200 responses are not replacements after the original is removed. Native
`--changed-feed-icons` covers both same-path pixel replacement and original-to-scaled
path movement in the timeline, sidebar and selected reader. The moved-path reader
fails without its path-aware resource identity. All four native image-change,
recovery and settings selectors pass after restoration. URL/homepage-indexed
notifications preserve the same checks. A 512-cell negative metadata lookup
allocation control fails pristine source and passes with session lookup tracking,
including successful retry after explicit cache cleanup.
Hidden timeline rows now skip image lookups without suppressing the selected
reader's icon; preference changes populate newly visible rows. Its pristine-source
native control fails, and all five restored image selectors pass.
Every network notification refreshes thumbnail choices and realized row geometry,
including unchanged permission and offline placeholders. Separate original-service
and original-native-handler controls fail notification and row-height assertions.
The restored geometry probe preserves the top row within one pixel in both directions
without HTTP traffic. Reader thumbnail sharing now applies only to standard layouts
with thumbnails enabled; its native column/None/standard/unified fixture passes,
while the original column behavior fails.
None now appears first in both native thumbnail choice controls, without renumbering
saved Windows preferences. Each original control independently fails its ordering
assertion; the restored native fixture preserves the selected mode. All five shared
thumbnail preference tests and both warning-free x64 builds pass.
The subsequent Swift transient-result alias and typed image-inserter base URL are
already covered by Windows behavior. Swift launch instrumentation, private renames
and singleton-constructor restrictions, plus UIKit preview/inspector changes, have
explicit platform-specific dispositions in the inventory.
Unchanged HTTP 200 and 304 image checks now save new ETag/Last-Modified values
alongside the next-check date, without rewriting pixels or announcing replacement.
Later responses without validators preserve the saved values; a new ETag-only
response clears an obsolete Last-Modified value. Three pristine-source controls
fail and all 287 image tests pass after restoration. Existing Windows oversized
thumbnail isolation also passes a direct same-URL feed-icon recovery regression.
The desktop View menu now groups sidebar, timeline, status-bar and toolbar
commands, preserving Windows commands and accelerators. Its native original-order
control fails, then passes after restoration; both x64 builds remain warning-free.
Reviewed UIKit edge-swipe, translucent find controls, image-viewer rotation and
iPhone Duo navigation-bar fixes, including their first-parent merge patches, are
explicitly skipped. The shared footnote-positioning merge is covered by its
earlier Windows port, not skipped with the iOS changes.
The AppKit vector-icon rasterization optimization is also skipped: Windows'
shared native icon path uses worker-side WIC raster decoding, not NSImage vector
drawing. This does **not** claim shared SVG icon support; that format remains
unsupported by the Windows shared native icon decoder.
Basic reader paragraph/top-offset anchoring was already supplied by Chromium and
is verified across actual narrow/wide WinUI reader-host sizes. The later fractional
anchor is now adapted: skip whitespace-only containers, retain the proportion
read within a paragraph and any gap offset, and ignore intermediate resize
telemetry. A native host timer restores the isolated-world anchor and reports the
settled scroll position, without enabling publisher JavaScript. This avoids
document timers that do not execute with the reader's script policy disabled.
The timer and handlers are released at shutdown; stale navigation contexts cannot
modify a new article. The WKWebView inline-script extraction is intentionally not
copied into publisher-accessible page globals.
The exact original reader, with a probe-only context accessor, fails proportional
reading-place preservation. A separate original-first-hit control records the
wrong whitespace-only container. All three restored native paragraph/fraction/gap
selectors pass in both resize directions and verify current saved positions.
The broader reader gate initially timed out because its deliberately held favicon
request was included in the hidden-icon port's new completion barrier. Its two
pre-release barriers now await only view operations, keeping complete image drains
after release and elsewhere. All **12 reader groups and both shutdown checks**
pass after this dependent probe correction; the older full-UI caveats below remain.
Six memory-only migration/reparse controls, six fetch-time/cache-miss controls
and both Large-mode selection cases fail their pristine implementations.
The temporary first-1,000 stage was ported and verified separately before its
removal; obsolete persistence and batching cases were replaced with the new behavior.
Three obsolete tier cases and the recurring-prune cadence case were removed;
retry reset/fallback coverage was updated and expanded. The timer, connectivity,
non-image and icon-fallback controls produce seven failures on the pristine
implementation; three pruning controls fail the pristine algorithm with
signature-only adapters. Restored implementations pass.
The native viewport and decode probes passed after priority removal. The real HTTP
viewport check covers overlapping moves in both directions, unchanged viewports
and never-visible metadata discovery, and fails with the original lookahead.
The updated viewport probe also verifies full fetch-operation completion off UI
and decoded-pixel retention when only HTML choices are cleared.
After the network-geometry port, one viewport run failed its offscreen-lookahead
assertion; its immediate diagnostic rerun and the decode probe passed. The
intermittent failure remains unexplained and is not a clean full-gate result.
Regular and probe x64 builds at the fetch-time integration checkpoint are
warning-free. All six focused cache retirement
tests passed at their port checkpoint.
These targeted results do not replace the full UI-gate results below.

The following verification history records earlier port stages; superseded
prefetch, priority-tier, exponential-retry and recurring-pruning assertions are
historical, not the current policy.

The last reader/header/sidebar/navigation gate passes **159 image tests and
32 of 33 UI groups** after scaled-icon persistence and signed-resource integration.
The remaining assertion is the existing responsive-menu open-during-resize
check ("A still-open menu was replaced during resizing"). The preceding gate
also hit that assertion; an earlier size/power/portal run additionally timed out
in the unrelated webpage text-deletion check. These are not clean full-gate passes.
The last complete passing gate remains **145 image tests and 33 UI groups** after
changed-image presentation and host-retry integration.
The full shared application suite now passes **517 tests**; focused image-parser
coverage remains **46 tests**. Regular and probe x64 builds are warning-free.
Subsequent chosen-URL/preload work brings the image suite to **164 passing tests**.
The focused native thumbnail probe now also passes with article-ID-based failure
targeting, alongside signed-request rejection and scaled-icon persistence.
Conditional-request isolation and response metadata pass **141 web tests**. Existing equivalent
behavior passes 28 binary-cache and 46 image-parser tests.
The focused native thumbnail probe
also verifies 1600x800 offline reader images, automatic document routing,
one-shot remote fallback with publisher scripts disabled, hidden-mode behavior,
portable selection copying without changing the displayed image, UI-captured
feed-relative image bases, settled-placeholder connectivity recovery, and a
real multi-frame TIFF whose first frame is too small. Ordinary
main-world fallback callbacks fail with disabled publisher scripts; the isolated
reader-world implementation passes. The original HTML copier fails the new
native selection assertion. One copy-probe run produced an incomplete result
file; its repeat passed all native groups.
An initial URL-base native run timed out; its diagnostic repeat passed. Later
connectivity and largest-frame probes passed, with warning-free regular/probe
builds. Negative controls also fail for queued-reader admission, excess slot
handoff, old URL bases, the former cache threshold, missing network recovery,
first-frame decoding, active-image eviction, and all seven conditional-request
isolation cases.

Changed-image controls fail without source notifications, representation
observers, the native UI subscription, and favicon-cache replacement. The native
probe verifies replacement dimensions in both the already-visible timeline icon
and already-ready reader header, an unchanged source path, UI-thread delivery,
matching sidebar revision, untouched unrelated rows, and retained document state.
One initial native run timed out; its diagnostic and restored runs passed.
An integrated run passed 32 of 33 groups but timed out opening the unrelated
responsive overflow menu; the subsequent complete gate passed all 33 groups.
Retry controls fail on the original fixed half-hour pause, pre-disk rejection,
permanent 408/429 handling and per-URL-only cooldowns. Coverage includes exact
retry boundaries, exponential capping, connectivity/permanent/success resets,
long and malformed `Retry-After`, other hosts, cached sources during cooldown,
and in-flight successful/permanent responses ending a host pause.

New controls fail for fixed validation dates, absent timeline source-size limits,
unpromoted shared-reader requests, unrestricted prefetch, captive-portal
permanent failures, missing warm-hit access accounting, 512-pixel small decoding,
derived-copy eviction, absent scaled-copy reads/invalidation, unbounded access
tracking, and unsigned reader routes. Warm-hit native checks verify no extra
decode/HTTP, daily source access, and conditional icon validation. The 256-pixel
native probe passes exact geometry, EXIF/multiframe selection, pixel rendering
and LRU accounting. Power-aware prefetch had one timeout followed by a passing
repeat. Derived-copy round-trip/removal, cold scaled-icon reuse, corruption
recovery and changed-source tests pass in the 159-test image suite.

The signed-image native diagnostic captured a correctly loaded 1600-pixel signed
image and completed unsigned/tampered images with zero natural width. Its
JavaScript assertion had an extra call suffix, subsequently corrected. Later
focused runs terminated before writing results in `Microsoft.UI.Xaml.dll`,
exception `0xc000027b`; a synchronous-cleanup control reproduced the crash.
Subsequent corrected full focused probes passed, including unsigned/tampered
rejection without an HTTP request, signed offline originals, portable copying,
fallback and changed visible icons. The article-ID-targeted consumer had an
early termination and a timeout before a passing run of the unchanged binary.
The latest full reader gate completed, with only the menu assertion described
above failing; it has not been rerun after the chosen-URL/preload API work.
Chosen-cache controls fail without snapshot reuse and pre-notification
invalidation. Regressions cover mode isolation/capacity, same-ID article
replacement, HTML-cache reload dependency, saved-only preloading, missing and
negative records, no preload notification, and cancellation followed by retry.
An actual held-worker preload check proves Large geometry waits while the UI
dispatcher remains responsive; the original no-preload layout path fails.

Native thumbnail decoding now has an independent four-active/sixty-waiting
queue. URL/mode requests coalesce; visible work precedes prefetches, newest first,
and visible joins promote already queued work as well as work still downloading.
Overflow is not an image failure and can retry from the saved original.
The focused `--thumbnail-decodes` probe passes real native decoding, independent
modes, admission/order, overflow/retry, and cancellation/draining at shutdown.
Restoring unbounded admission and removing decode promotion separately fail the
new checks; the restored implementation passes. Regular/probe builds and all
164 image tests pass. Three full-thumbnail attempts terminated in the previously
observed early XAML `0xc000027b` before reaching the new queue checks; they are not
counted as passes. UIKit snapshot reload/reconfigure and AppKit image-only update
changes are covered by existing in-place WinUI view updates, not by reloading
the bound article collection. Failed-candidate resolution already awaits HTML
discovery while retaining same-article geometry until its result is known.

The x64 Windows application builds with zero warnings/errors. The earlier complete parser
suite passed 535 tests. Earlier
related checks covered remote-account synchronization, OPML autosave, attachment
and thumbnail storage/migration, and NewsBlur model decoding.

New regressions were checked against pre-port behavior. Controls include lazy
image sources, tracking names, responsive-image choice, CSS-hidden images,
primary media, short untitled posts, versioned templates, and publisher duplicate
images. Exact restorations of the original shared remote adapter and enclosure
URL resolver proved the new metadata and protocol-relative-image assertions fail
without their corresponding Windows adaptations.

The isolated `--timeline-visibility` WinUI probe passes in standard and column
layouts, including virtualized rows, pinned headers, minimum upward movement,
centered downward movement, following-row context, and no-op movement. Restoring
the exact original selection-scroll path makes this probe fail. Three geometry
regressions also failed against the earlier minimum-scroll implementation.

The standalone `--status-bar` WinUI probe passes count cycling with hidden unread
counts, worker-thread and native clock notifications, full-URL Copy, gear-menu
sidebar toggling, divider alignment at three sidebar widths, Current Activity
actions, theme sharing, and two-window visibility. Original menu, count-action,
clock-hook, and centered-divider controls fail their new assertions. Restoring
the original refresh-session disposal also fails the completion-metadata
notification regression. The original local delegate fails the successful
refresh timestamp assertion, while cancellation preserves the prior date.

The reader/header/sidebar/navigation gate passes 57 image tests and
33 UI groups after the standard timeline integration. Its first run hit the
unchanged open-menu resize timing assertion; the repeat passed all groups.
Three subsequent focused failure-notification cases bring the image suite to
60 passing tests. The selected refresh/progress/lifecycle/worker tests pass all
50 cases. Regular and probe x64 Windows builds have zero warnings/errors.

The isolated version-label probe passes full-label Copy in both Preferences and
About without writing the real clipboard. Restoring each original window fails
the corresponding assertion. Seven plain-text address assertions also fail
after restoring the exact original explicit-link-only implementation; the
restored port passes all 18 targeted plain-text cases.

The image suite passes 60 tests, including thumbnail priority, recent-failure
fallback, metadata restart/batching/expiry, atomic-write rollback, HTML discovery,
and ordered fallback after cold reads. Restoring the exact single-image finder
with record-shape compatibility only fails both multi-candidate regressions.
The Core suite passes 332 tests, including 43 native image cases; restoring the
original PNG encoder path fails the opaque-JPEG assertion while the alpha-channel
case remains PNG. Original cache-cleaner and Current Activity implementations
fail their new thumbnail assertions.

The isolated `--thumbnails` WinUI probe passes worker initialization/decoding,
UI-thread notifications, coalesced discovery/decoding, mode isolation, decoded-LRU
eviction/accounting, visible native pixels, aspect-fill cropping, rounded
clipping, light/dark placeholders, view recycling, offline disk reuse, low-memory
cleanup, and shutdown. Original PNG-only processing and unlimited-memory cache
paths fail four new regressions; removing the network gate fails the offline
case. The original finder fails size-only fallback, and shared failure storage
fails both icon-safety regressions. All temporary controls were restored.

The same probe also verifies actual standard timeline rows, HTML-only
thumbnails, failing-provided-image fallback, UI-thread permanent-failure events,
bounded lookahead, immutable article replacement, rejection of a late previous
image, column exclusion, and scrolling after template changes. Restoring the
exact original row template or model update fails its respective new check.

Large-mode integration additionally passes 32 defaults tests and the 60-image,
33-group reader/header/sidebar/navigation gate. Native probes verify persisted
settings, UI-thread peer notifications, menu state, mode switching, selection,
compact image-less rows and failure refresh that leaves unrelated requests
alone. Exact original size/failure methods fail the corresponding checks.
The refined view's DPI-aware pixel probes verify whole-image fit, custom fill,
portrait top/bottom visibility, top-aligned crop, centered wide crop, resize and
rounded clipping; actual rows verify fixed height and icon/text alignment.
The original visual tree and previous size method fail the new checks. All
temporary controls were removed; restored native probes and regular builds pass
without warnings or errors.

The three-mode port adds five migration/invalid-value regressions. Removing the
legacy adapter fails the previous-large case, and the exact original visibility
predicate fails native hidden-mode propagation. Restored native checks verify
menu/Preferences round trips, None persistence, no request for a newly realized
hidden row, locked-file UI recovery and selected-row visibility. The subsequent
60-image/33-group reader gate and regular build pass.

Feed-icon coverage adds nine policy/invalid-value cases, native Automatic
single-feed suppression, Always/Never behavior, the column exception, shared
Preferences updates, save-failure recovery and icon-aware thumbnail alignment.
The original row icon wiring fails the new Never assertion. The first broad
gate exposed two older favicon-pixel checks that assumed Always; those checks
now select that mode explicitly, and the restored 60-image/33-group gate passes.

The availability regression renders the actual offline placeholder and drains
its requests before another consumer loads the image. Rendering is essential:
deferred WinUI binding phases can otherwise rebind the cell and accidentally
hide a missing availability subscription. After that precondition, restoring
the original missing subscriptions fails the no-scroll recovery assertion.
The restored native suite, 60-image/33-group reader gate, and regular/probe
builds pass. All temporary tracing and negative-control changes were removed.

The shared-source port passes 63 image tests, 134 Web tests and all 495 shared
tests. Coverage includes concurrent icon/thumbnail consumers with independent
cancellation, one disk source with distinct encoded sizes, offline source reuse,
corrupt-source repair, no duplicate HTTP-body storage, and one-time retired-folder
migration without deleting current sources, favicons or browser data.
Restoring the original per-size disk/network path, unconditional HTTP response
storage and old cleanup predicate fails all five selected controls. Restored
native thumbnails and the 63-image/33-group reader gate pass, and regular/probe
builds have zero warnings/errors. The temporary controls were restored.

Direct display-size decoding passes the 63-image/33-group reader gate and native
thumbnail suite. Native assertions cover 512/1200-pixel decode sizes, EXIF-rotated
dimensions and rendered pixels, too-small/narrow rejection, separate icon
usability, offline source reads and decoded-cache eviction. Restoring the original
untransformed decoder, ignoring EXIF, and omitting native dimension rejection each
fail their corresponding new assertion. All controls were restored; regular and
probe builds pass with zero warnings/errors.

Source metadata coverage brings the image suite to 69 passing tests. It checks
stored (not original) dimensions/byte counts, HTTP validators, suitability after
restart and beyond failure expiry, corrected metadata, atomic write failures and
finder-local decode exclusions. Restoring the original source-save, startup-load
and finder paths fails six assertions. Removing native codec-error recovery
fails a deterministic injected WIC error; restored native thumbnails and the
69-image/33-group reader gate pass, with warning-free regular/probe builds.

The disk-budget port passes 77 image tests and five cache-cleaner tests, covering
LRU targets, hard-cap recent-use eviction, save-grace boundaries, actual startup
and post-download deletion, daily access updates, batched deletion rollback and
preservation of shared sources. Six original-path assertions fail without
budget callbacks, transactional deletion and the updated cleaner; a seventh
control detects deletion of a freshly replaced file with an old metadata row.
Restored native thumbnails and regular/probe builds pass. The first broad reader
run timed out in unchanged peer-window sidebar ordering; the repeat passes all
77 image tests and 33 reader/header/sidebar/navigation groups.

Conditional revalidation brings the image suite to 94 passing tests; all 134 Web
tests also pass. Cases cover immediate cached display during a held request,
conditional headers, 304 retention, replacement, transport/HTTP/decoder failures,
thumbnail/network exclusions, shutdown cancellation, schema migration and
freshness bounds. Removing icon-check wiring, date selection and the migration
fails eight assertions. Restored native thumbnails, the 94-image/33-group reader
gate and warning-free regular/probe builds pass.

The broader backend run has one existing failure:
`AccountManagerTests.UnsupportedAccountFilesAreKept` throws
`InvalidDataException` because an existing default-account profile is not local.
The implementation and test files for that failure are unchanged from Windows
baseline `106603d`. Do not interpret that run as a completely passing full suite,
or fix the unrelated account-profile behavior as part of this synchronization.

## What changed upstream

- Desktop navigation fixes: magnet links, timeline scrolling and column sizing,
  sidebar unread-count layout, double-click behavior, and selection restoration.
- A desktop status bar with activity, refresh time, layout/theme commands, and
  visibility preferences.
- Media RSS and JSON Feed attachment metadata, attachment persistence, remote
  service images/enclosures, audio/video/image rendering, and primary-media
  template macros.
- Timeline thumbnails, HTML image discovery, configurable thumbnail/icon sizes,
  asynchronous decoding, shared image caches, conditional requests, retry/backoff,
  per-host limits, disk budgets, icon fallback/revalidation, and cache migration.
- Appearance and timeline preferences: sidebar icons/text size, visible smart
  feeds, feed icons, separators, full titles, read-item fading, byline placement,
  and grayscale icons.
- Reader fixes for MacRumors, FreshRSS footnotes, Rust blog noscript content,
  lazy-loaded iframes, duplicate publisher images, scroll anchors, and footnotes.
- New Plum and Gray article themes and updated default-theme styling.
- Parser/scanner fixes and tests, including Media RSS merging, Gravatar authors,
  raw-text HTML elements, entity decoding, and Atom XHTML CDATA titles.
- iPhone/iPad-specific settings, swipe/rotation/split-view/image-viewer behavior,
  UIKit changes, Apple build tooling, appcasts, and release bookkeeping.

Platform code is assessed by behavior, not just its directory: a desktop feature
implemented in AppKit may still need a Windows equivalent. Apple-specific
toolchain changes do not require translating Swift locks or UIKit APIs into C#.

## Reader theme compatibility

The 2026-11-15 follow-up in `a7dd3a2` closes the missing-theme carry-forward gap.
Default and all ten canonical bundles now ship: Appanoose, Biblioteca, Gray,
Hyperlegible, NewsFax, Plum, Promenade, Sepia, Tiqoe Dark and Verdana Revival.
Source `8060219b...` is now Ported, and `6ba1b38e...` includes the full versioned
template collection. Source content is preserved with whitespace-only
normalization, and embedded font bytes and required notices are retained.
The unused duplicate Apple `Resources/Themes` deletion remains a platform skip.

The loader prefers `template7.3.html` when present, otherwise `template.html`.
Theme authors can keep a legacy template for older NetNewsWire releases and put
the new media slots in the versioned template. Windows continues to accept
`Info.json` as an alternative to `Info.plist`; optional Apple Finder metadata is
not used by the Windows reader.

Native theme menus and Preferences share sorted unique names and current
selection. File and metadata changes update open readers/controls, and deletion
of the selected theme restores Default. File-backed CSS is processed and served
with theme-local resources through owned asynchronous requests; distinct theme
origins isolate same-named assets and font CORS works. The Windows private
resource endpoint never serves parent paths or reparse-point targets.

Imports inspect a staged snapshot and require creator/metadata confirmation
before installation, plus explicit approval before replacing existing files.
Cancellation and window close discard staging without replacing the installed
theme. Existing Windows auto-selection of an accepted import remains.
All eleven themes and these workflows have native and reverted-production
controls. A fresh x64 package contains the full set; installed release delivery
remains separate from source and package-content verification.

The document base is the extracted-content URL or article link, falling back to
the feed's home page and then its feed URL. Relative URLs resolve against that
base, so a template must not assume `document.baseURI` identifies an article.

| Template slot | Rendered content |
|---|---|
| `[[primary_media]]` | A video, otherwise audio with artwork, otherwise a lead image, normally before the body. |
| `[[enclosures]]` | Remaining audio, video, and images, normally after the body. |

Lead-image selection prefers the article image, then the first image enclosure,
then the thumbnail. Media already embedded in the body is omitted, including
resized copies and stills of an embedded YouTube video. Primary video consumes its
poster rather than displaying that image separately. Untitled posts shorter than
2,048 text elements keep their images after the text but can still have primary
audio or video.

Without a primary-media slot, the article's image can appear among the enclosures,
but a thumbnail-only fallback is not added. Without an enclosure slot, the reader
appends enclosures to a wrapper around the body; selectors that assume direct
children of `.articleBody` may need adjusting. Slot detection searches literal
template text, so do not put slot macros in template comments.

Media markup has no inline styling. Themes can override `nnw-primary-media`,
`nnw-primary-image`, `nnw-primary-image-caption`, `nnw-enclosures`,
`nnw-enclosure-image`, `nnw-enclosure-audio`, `nnw-enclosure-video`, and
`nnw-enclosure-caption`. Feed-supplied dimensions are included only when both are
positive; the lead-image caption is omitted when it repeats the article title.
Generated media URLs remain restricted to HTTP(S) on Windows.

## Explicit Windows footer and window-chrome exception

The November 16 user-requested layout combines the old pane footers and the
ported status bar into one 32-DIP strip. Sidebar count/last-refresh cycling and
Current Activity remain; the article list retains its original totals, and the
reader retains feed/author/date information, hovered links and webpage URLs.
The theme picker stays at the far right. Column layout keeps its combined
timeline/detail status; reading-only and responsive layouts omit hidden panes.
Hiding the status bar hides the whole strip, without an old-footer fallback.

The follow-up request moves the unchanged gear menu to the top-right of the
main menu-bar row. A separate auto-sized column reserves its space without
reparenting canonical menu controls or interfering with overflow. The combined
article-list/reader container is flush to its outer edges, with only the
top-left corner rounded. The sidebar gutter shrinks from twelve to ten DIP,
preserving an eight-DIP resize target and the existing feed-row alignment.

The November 17 seam correction keeps the container unraised with a
left/top/right border; the footer owns the sole horizontal separator. The
follow-up clarification preserves the original subtle left shadow, using a
separate `ThemeShadow` caster at the original Z elevation of 16. Its
non-interactive layer is clipped to the pane's left edge and the content row,
keeping shadow out of both the translucent bottom fill and the footer.
Native child corners were already square; this does not restyle the article
list or change its native scrolling.

The November 18 follow-up places the article-list scrollbar below visible
toolbar and column headings without changing native scrolling or removing the
acrylic content underlay. The side-by-side divider occupies only its one-DIP
line; its eight-DIP resize target overlays the reader, away from the list
scrollbar. The footer divider follows the same geometry. The sidebar rail moves
two DIP farther right while retaining feed-row/header widths and the ten-DIP
gutter; the resize target overlaps the pane edge instead of the scrollbar.

The hidden-toolbar options button moves four DIP right and uses a 48-DIP
proximity area, fading and sliding eight DIP right when dismissed and left
when revealed. Keyboard focus, touch/pen input and an open menu preserve access.
Because WebView2 pointer movement does not bubble through XAML, an active window
with hidden headers samples native cursor state every 50 ms; inactive windows
and visible toolbars do not poll. This adds no page scripts, input interception
or pointer-driven header layout, and honors the system reduced-motion setting.

The column-view footer follow-up places article/webpage information immediately
after the timeline totals, left-aligned and separated by a short themed vertical
rule. Short totals use their natural width; long totals retain the former
one-third text-space limit so narrow windows still reserve room for article
information and the far-right theme picker. Other layouts do not show this rule.

These are explicit Windows UX exceptions, not newly processed upstream commits.
They do not change the `7908c801bf7c97fa7cca9ef78cf51b33fb853e6a` watermark or the
source-ledger dispositions. Future footer/chrome ports must integrate into this
single row rather than adding a second status bar or moving the gear back.
Focused native coverage and its limits are recorded in `TEST_AUDIT.md`.

## Explicit Windows input-motion exception

The later November 16 request supersedes the earlier wheel-inertia behavior:
mouse-wheel and touchpad inertia is off by default, while touchscreen momentum
remains. `useWheelInertia=false` is the shared new default, including for
profiles with the old browser-only experimental preference. The sidebar scroll
viewer retains touch/pen inertia and disables wheel inertia; both browser panes
use direct scrolling without the additional easing listener. Preferences
retains an explicit opt-in and reports when a browser restart is required.

The subsequent article-list request supersedes applying that preference to the
timeline. Its vertical list and horizontal column wrapper now use unmodified
WinUI scrolling for all input devices, with no custom wheel/inertia handlers,
manipulation cancellation or middle-button autoscroll. Selection/navigation
reveal and thumbnail viewport observers remain; they are not gesture handlers.
Do not reattach the sidebar/browser input policy to the article list.

This is a user-approved Windows UX exception, not an upstream source change.
Do not re-enable wheel coasting merely to mirror a later Mac implementation.
Physical-input/graphics-latency limitations and the independent event/frame
measurements remain documented in `PARITY_REVIEW.md` and `TEST_AUDIT.md`.

## Continuing the synchronization

There are no `Pending` entries at this checkpoint. For a subsequent source update,
add the new descendant commits to the inventory in topological order.
Review each source diff against the Windows implementation before deciding to
port, mark already covered, or skip with an explicit reason. Keep implementation
commits separate and include the full source hash in `NetNewsWire-Commit`.
Only advance a fully incorporated watermark once every predecessor is resolved;
a later individually ported fix is not a new whole-repository baseline.

To inventory a future update from the last fully incorporated watermark:

```powershell
$baseline = '43964754dcabd6b5eeaae9ea68ab20bd6bb2c8ce'
$tip = git -C D:\NetNewsWire rev-parse origin/main
git -C D:\NetNewsWire log --reverse --topo-order --format='%H %s' "$baseline..$tip"
git -C D:\NetNewsWire diff $baseline $tip
```

Compare the full newly reachable range with `--ancestry-path`, rather than
unconditionally filtering out topic branches. The original `fb086eb...` range
contained a merge of old historical ancestry: 11,565 reachable commits versus
505 descendants. In contrast, the November 30 range had 181 relevant newly
reachable commits but only 164 descendants. Inspect the branch/merge relationship
before excluding history, and review combined merge diffs for unique resolutions.
Use the fetched tip explicitly when an invalid-path error leaves `HEAD` stale.

The historical audit in `TEST_AUDIT.md` remains pinned to its original baseline;
this file and the inventory track subsequent synchronization separately.
