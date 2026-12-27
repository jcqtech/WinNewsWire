using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using WinNewsWire.ActivityLog;
using WinNewsWire.Core;
using WinNewsWire.HTMLMetadata;
using WinNewsWire.Web;
using Xunit;
using ActivityLogger = WinNewsWire.ActivityLog.ActivityLog;

namespace WinNewsWire.Images.Tests;

public sealed class FeedImageDownloaderTests
{
    private const string Home = "https://site.test/";
    private const string Feed = "https://site.test/feed";
    private static readonly byte[] Image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aZssAAAAASUVORK5CYII=");

    [Fact]
    public async Task CachedIconsNeverStartDownloadsAndUseTheSameHomepageMapping()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Image)));
        var feed = new FeedImageSource(Feed, Home, FaviconUrl: Home + "favicon.png");
        Assert.Null(fixture.Images.CachedIcon(feed));
        Assert.Empty(fixture.Requests);
        var image = await fixture.Images.FaviconAsync(feed);
        Assert.NotNull(image);
        await fixture.ImageDatabase.SaveHomePageFaviconAsync(Home, image.Url);
        Assert.Same(image, fixture.Images.CachedIcon(feed with { FaviconUrl = null }));
        Assert.Null(fixture.Images.CachedIcon(feed with { FaviconUrl = null, HomePageUrl = "https://new.test/" }));
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task PreferredIconsUseFaviconsOnlyAfterEarlierSourcesAreUnavailable()
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/own.png" => Response(HttpStatusCode.NotFound),
            "/" => HtmlResponse(""),
            "/favicon.png" => Response(HttpStatusCode.OK, Image),
            _ => throw new InvalidOperationException("Unexpected preferred-icon source.")
        }));
        var image = await fixture.Images.PreferredIconAsync(new(Feed, Home,
            FaviconUrl: Home + "favicon.png", IconUrl: Home + "own.png"));
        Assert.Equal(Home + "favicon.png", image?.Url);
        Assert.Equal([Home + "own.png", Home, Home + "favicon.png"], fixture.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreferredIconsDoNotStartLaterSourcesWhileAnEarlierOneIsLoading(bool declared)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/" && !declared)
                return HtmlResponse("<link rel='apple-touch-icon' href='/preferred.png'>");
            Assert.Equal("/preferred.png", request.RequestUri.AbsolutePath);
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Response(HttpStatusCode.OK, Image);
        });
        var pending = fixture.Images.PreferredIconAsync(new(Feed, Home, FaviconUrl: Home + "favicon.png",
            IconUrl: declared ? Home + "preferred.png" : null));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(pending.IsCompleted);
            Assert.Equal(declared ? 1 : 2, fixture.Requests.Count);
            release.TrySetResult();
            Assert.Equal(Home + "preferred.png", (await pending)?.Url);
            Assert.DoesNotContain(Home + "favicon.png", fixture.Requests);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task HomepageMappingAndReplacementAreSharedByEveryRequestingFeed()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var available = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updated = new ConcurrentDictionary<string, bool>();
        await using var fixture = new Fixture(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/")
            {
                await release.Task.WaitAsync(ct);
                return HtmlResponse("<link rel='apple-touch-icon' href='/new.png'>");
            }
            return Response(HttpStatusCode.OK, Image);
        });
        await fixture.ImageDatabase.SaveHomePageIconAsync(Home, Home + "saved.png");
        fixture.Images.FeedIconDidBecomeAvailable += (_, image) =>
        {
            if (image.Image.Url != Home + "new.png") return;
            updated[image.Feed.FeedUrl] = true;
            if (updated.Count == 2) available.TrySetResult();
        };
        try
        {
            Assert.Equal(Home + "saved.png", (await fixture.Images.IconAsync(new(Feed, Home))
                .WaitAsync(TimeSpan.FromSeconds(10)))?.Url);
            Assert.Equal(Home + "saved.png", (await fixture.Images.IconAsync(new(Home + "second-feed", Home))
                .WaitAsync(TimeSpan.FromSeconds(10)))?.Url);
            release.TrySetResult();
            await available.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(updated.ContainsKey(Feed));
            Assert.True(updated.ContainsKey(Home + "second-feed"));
            await fixture.ReopenImagesAsync();
            Assert.Equal(Home + "new.png", (await fixture.Images.IconAsync(new(Home + "third-feed", Home)))?.Url);
            Assert.Equal(1, fixture.Requests.Count(url => url == Home + "saved.png"));
            Assert.Equal(1, fixture.Requests.Count(url => url == Home + "new.png"));
            Assert.Equal(1, fixture.Requests.Count(url => url == Home));
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task InitialHomepageDownloadCannotOverwriteANewerMetadataReplacement()
    {
        int pages = 0;
        var downloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var available = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/")
                return HtmlResponse($"<link rel='apple-touch-icon' href='/{(++pages == 1 ? "old" : "new")}.png'>");
            if (request.RequestUri.AbsolutePath == "/old.png")
            {
                downloading.TrySetResult();
                await release.Task.WaitAsync(ct);
            }
            return Response(HttpStatusCode.OK, Image);
        });
        fixture.Images.FeedIconDidBecomeAvailable += (_, image) =>
        {
            if (image.Image.Url == Home + "new.png") available.TrySetResult();
        };
        Assert.NotNull(await fixture.Images.IconAsync(new(Feed, Home, IconUrl: Home + "new.png")));
        var original = fixture.Images.IconAsync(new(Feed, Home));
        try
        {
            await downloading.Task.WaitAsync(TimeSpan.FromSeconds(10));
            fixture.Clock.Advance(TimeSpan.FromDays(7));
            Assert.Equal(Home + "new.png", (await fixture.Metadata.GetMetadataAsync(Home))?.BestHomePageIconUrl());
            await available.Task.WaitAsync(TimeSpan.FromSeconds(10));
            release.TrySetResult();
            await original;
            Assert.Equal(Home + "new.png", fixture.ImageDatabase.HomePageIconUrl(Home));
            Assert.Equal(Home + "new.png", (await fixture.Images.IconAsync(new(Feed, Home)))?.Url);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task ChangingHomepageDoesNotReuseThePreviousFeedMapping()
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/"
                ? HtmlResponse($"<link rel='apple-touch-icon' href='https://{request.RequestUri.Host}/icon.png'>")
                : Response(HttpStatusCode.OK, Image)));
        Assert.Equal(Home + "icon.png", (await fixture.Images.IconAsync(new(Feed, Home)))?.Url);
        const string otherHome = "https://other.test/";
        Assert.Equal(otherHome + "icon.png", (await fixture.Images.IconAsync(new(Feed, otherHome)))?.Url);
        Assert.Equal(Home + "icon.png", fixture.ImageDatabase.HomePageIconUrl(Home));
        Assert.Equal(otherHome + "icon.png", fixture.ImageDatabase.HomePageIconUrl(otherHome));
    }

    [Fact]
    public async Task HomepageAbsenceSkipsMetadataUntilItsFiveDayDeadline()
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/"
                ? HtmlResponse("<link rel='apple-touch-icon' href='/icon.png'>")
                : Response(HttpStatusCode.OK, Image)));
        await fixture.ImageDatabase.SaveHomePageIconAsync(Home, null);
        Assert.Null(await fixture.Images.IconAsync(new(Feed, Home)));
        Assert.Empty(fixture.Requests);
        fixture.Clock.Advance(ImageDatabase.FailureRetry);
        Assert.Equal(Home + "icon.png", (await fixture.Images.IconAsync(new(Feed, Home)))?.Url);
        Assert.False(fixture.ImageDatabase.HomePageHasNoIcon(Home));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyAvailableMetadataCanEstablishHomepageIconAbsence(bool available)
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(available
            ? HtmlResponse("") : Response(HttpStatusCode.ServiceUnavailable)));
        Assert.Null(await fixture.Images.IconAsync(new(Feed, Home)));
        Assert.Equal(available, fixture.ImageDatabase.HomePageHasNoIcon(Home));
    }

    [Fact]
    public async Task FaviconNetworkRecoveryPreservesServerRetryAfter()
    {
        int attempts = 0;
        await using var fixture = new Fixture((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/") return Task.FromResult(HtmlResponse(""));
            if (++attempts == 1)
            {
                var response = Response(HttpStatusCode.ServiceUnavailable);
                response.Headers.RetryAfter = new(TimeSpan.FromMinutes(90));
                return Task.FromResult(response);
            }
            return Task.FromResult(Response(HttpStatusCode.OK, Image));
        });
        var feed = new FeedImageSource(Feed, Home, FaviconUrl: Home + "own.png");
        Assert.Null(await fixture.Images.FaviconAsync(feed));
        var available = new TaskCompletionSource<FeedIconImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Images.FaviconDidBecomeAvailable += (_, image) => available.TrySetResult(image);
        fixture.Images.DownloadedImages.NetworkStatusChanged(null, true);
        fixture.Images.NetworkStatusChanged(null, true);
        Assert.Equal(1, attempts);
        Assert.False(available.Task.IsCompleted);
        fixture.Clock.Advance(TimeSpan.FromMinutes(90));
        fixture.Images.DownloadedImages.NetworkStatusChanged(null, true);
        fixture.Images.NetworkStatusChanged(null, true);
        Assert.Equal(feed.FaviconUrl, (await available.Task.WaitAsync(TimeSpan.FromSeconds(10))).Image.Url);
        Assert.Equal(2, attempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FaviconFailuresRecoverOnConnectivityWithoutAnotherLookupOrDuplicateRetry(bool declared)
    {
        bool online = false;
        int notifications = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var available = new TaskCompletionSource<FeedIconImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/") return HtmlResponse("<link rel='icon' href='/home.png'>");
            if (!online) return Response(HttpStatusCode.InternalServerError);
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Response(HttpStatusCode.OK, Image);
        });
        var feed = new FeedImageSource(Feed, Home, FaviconUrl: declared ? Home + "own.png" : null);
        Assert.Null(await fixture.Images.FaviconAsync(feed));
        int requests = fixture.Requests.Count;
        fixture.Images.FaviconDidBecomeAvailable += (_, image) =>
        {
            Interlocked.Increment(ref notifications);
            available.TrySetResult(image);
        };
        try
        {
            fixture.Images.NetworkStatusChanged(null, false);
            Assert.Equal(requests, fixture.Requests.Count);
            online = true;
            fixture.Images.DownloadedImages.NetworkStatusChanged(null, true);
            fixture.Images.NetworkStatusChanged(null, true);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            fixture.Images.NetworkStatusChanged(null, true);
            Assert.Equal(requests + 1, fixture.Requests.Count);
            release.TrySetResult();
            var recovered = await available.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(feed, recovered.Feed);
            Assert.Equal(Home + (declared ? "own.png" : "home.png"), recovered.Image.Url);
            Assert.Equal(declared ? null : recovered.Image.Url, fixture.ImageDatabase.FaviconUrl(Home));
            await fixture.Images.DisposeAsync();
            Assert.Equal(1, notifications);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task DifferentFeedsShareTheSameIconLoadAndRepresentation()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Bitmap(192, 96))),
            maxPixelSize: 48);
        var images = await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            fixture.Images.IconAsync(new(Home + "feed-" + index, Home, IconUrl: Home + "icon.bmp"))));
        var first = Assert.IsType<DownloadedImage>(images[0]);
        Assert.All(images, image => Assert.Same(first, image));
        AssertPngSize(first.Data, 48, 24);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FaviconsAndFeedIconsShareOneRepresentationAndLoad(bool faviconFirst)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (_, ct) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Response(HttpStatusCode.OK, Bitmap(192, 96));
        }, maxPixelSize: 48);
        try
        {
            var requests = Enumerable.Range(0, 8).Select(index =>
            {
                var feed = new FeedImageSource(Home + "feed-" + index, Home,
                    FaviconUrl: Home + "icon.bmp", IconUrl: Home + "icon.bmp");
                return (index % 2 == 0) == faviconFirst ? fixture.Images.FaviconAsync(feed) : fixture.Images.IconAsync(feed);
            }).ToArray();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            release.TrySetResult();
            var images = await Task.WhenAll(requests);
            var first = Assert.IsType<DownloadedImage>(images[0]);
            Assert.All(images, image => Assert.Same(first, image));
            AssertPngSize(first.Data, 48, 24);
            Assert.Single(fixture.Requests);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task ExplicitFaviconSkipsDiscoveryAndUsesTheNativeMd5Filename()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Image)));
        var first = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(new(Feed, Home, Home + "icon.png")));
        Assert.True(File.Exists(first.Path));
        Assert.Equal(fixture.NativePath(Home + "icon.png"), first.Path);
        fixture.Images.EmptyCache();
        var second = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(new(Feed, Home, Home + "icon.png")));
        Assert.Equal(first.Data, second.Data);
        Assert.Single(fixture.Requests);
        Assert.Null(fixture.ImageDatabase.FaviconUrl(Home));
    }

    [Fact]
    public async Task UnsupportedDeclaredFaviconsFallBackToHomepageDiscovery()
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/"
            ? HtmlResponse("<link rel='icon' href='/good.png'>") : Response(HttpStatusCode.OK, Image)));
        var image = await fixture.Images.FaviconAsync(new(Feed, Home, FaviconUrl: "data:image/png;base64,AA"));
        Assert.Equal(Home + "good.png", image?.Url);
        Assert.Equal([Home, Home + "good.png"], fixture.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    public async Task FailedDeclaredFaviconsUseHomepageCandidatesInTheSameRequest(HttpStatusCode failure, bool savedDeclared)
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/bad.png" => Response(failure, "<html>Not an image</html>"u8.ToArray()),
            "/" => HtmlResponse("<link rel='icon' href='/good.png'>"),
            "/good.png" => Response(HttpStatusCode.OK, Image),
            _ => throw new InvalidOperationException("Unexpected declared-favicon fallback request.")
        }));
        if (savedDeclared) await fixture.ImageDatabase.SaveHomePageFaviconAsync(Home, Home + "bad.png");
        var image = await fixture.Images.FaviconAsync(new(Feed, Home, FaviconUrl: Home + "bad.png"));
        Assert.Equal(Home + "good.png", image?.Url);
        Assert.Equal(Home + "good.png", fixture.ImageDatabase.FaviconUrl(Home));
        Assert.Equal([Home + "bad.png", Home, Home + "good.png"], fixture.Requests);
    }

    [Fact]
    public async Task DiscoverySkipsUnsupportedAndFailedCandidatesWithoutStalling()
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/" => HtmlResponse("<link rel='icon' href='data:image/png;base64,AA'><link rel='icon' href='/icon.svg'><link rel='icon' href='/bad.png'><link rel='icon' href='/good.png'>"),
            "/bad.png" => Response(HttpStatusCode.NotFound),
            "/good.png" => Response(HttpStatusCode.OK, Image),
            _ => throw new InvalidOperationException("Unexpected candidate: " + request.RequestUri)
        }));
        var image = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(new(Feed, Home)));
        Assert.Equal(Home + "good.png", image.Url);
        Assert.Equal([Home, Home + "bad.png", Home + "good.png"], fixture.Requests);
        Assert.True(fixture.ImageDatabase.RecentlyFailed(Home + "bad.png"));
        Assert.Equal(image.Url, fixture.ImageDatabase.FaviconUrl(Home));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task RootFaviconIsAvailableEvenWhenHomepageMetadataCannotBeDownloaded(HttpStatusCode homepageStatus)
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/" => Response(homepageStatus),
            "/favicon.ico" => Response(HttpStatusCode.OK, Image),
            _ => throw new InvalidOperationException("Unexpected image request.")
        }));

        var image = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(new(Feed, Home)));

        Assert.Equal(Home + "favicon.ico", image.Url);
        Assert.Equal([Home, Home + "favicon.ico"], fixture.Requests);
        Assert.Equal(image.Url, fixture.ImageDatabase.FaviconUrl(Home));
        Assert.False(fixture.ImageDatabase.HomePageHasNoFavicon(Home));
    }

    [Fact]
    public async Task NonImageFaviconsAreTransientAndCannotRecordAnEmptyHomepage()
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/"
            ? HtmlResponse("") : HtmlResponse("<p>Captive portal login</p>")));
        Assert.Null(await fixture.Images.FaviconAsync(new(Feed, Home)));
        Assert.False(fixture.ImageDatabase.HomePageHasNoFavicon(Home));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(Home + "favicon.ico"));
        Assert.True(fixture.Images.DownloadedImages.IsWaitingToRetry(Home + "favicon.ico"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavedFaviconNonImagesRediscoverWithoutLosingTheSavedUrlUnlessAReplacementLoads(bool findsReplacement)
    {
        const string saved = Home + "stale.png";
        const string replacement = Home + "new.png";
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/stale.png" => HtmlResponse("<p>Not an image</p>"),
            "/" => HtmlResponse(findsReplacement ? "<link rel='icon' href='/new.png'>" : ""),
            "/new.png" => Response(HttpStatusCode.OK, Image),
            _ => Response(HttpStatusCode.NotFound)
        }));
        await fixture.ImageDatabase.SaveHomePageFaviconAsync(Home, saved);
        var image = await fixture.Images.FaviconAsync(new(Feed, Home));
        Assert.Equal(findsReplacement ? replacement : null, image?.Url);
        Assert.Equal(findsReplacement ? replacement : saved, fixture.ImageDatabase.FaviconUrl(Home));
        Assert.False(fixture.ImageDatabase.HomePageHasNoFavicon(Home));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(saved));
        Assert.Equal([saved, Home, findsReplacement ? replacement : Home + "favicon.ico"], fixture.Requests);
    }

    [Fact]
    public async Task SavedFaviconReplacementsNotifyEveryConsumerWithoutAnotherLookup()
    {
        var metadataStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseMetadata = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var available = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updated = new ConcurrentDictionary<string, bool>();
        await using var fixture = new Fixture(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/")
            {
                metadataStarted.TrySetResult();
                await releaseMetadata.Task.WaitAsync(ct);
                return HtmlResponse("<link rel='icon' href='/new.png'><link rel='icon' href='/saved.png'>");
            }
            return Response(HttpStatusCode.OK, Image);
        });
        await fixture.ImageDatabase.SaveHomePageFaviconAsync(Home, Home + "saved.png");
        fixture.Images.FaviconDidBecomeAvailable += (_, image) =>
        {
            if (image.Image.Url != Home + "new.png") return;
            updated[image.Feed.FeedUrl] = true;
            if (updated.Count == 2) available.TrySetResult();
        };
        try
        {
            Assert.Equal(Home + "saved.png", (await fixture.Images.FaviconAsync(new(Feed, Home))
                .WaitAsync(TimeSpan.FromSeconds(10)))?.Url);
            Assert.Equal(Home + "saved.png", (await fixture.Images.FaviconAsync(new(Home + "second-feed", Home))
                .WaitAsync(TimeSpan.FromSeconds(10)))?.Url);
            await metadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            releaseMetadata.TrySetResult();
            await available.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(updated.ContainsKey(Feed));
            Assert.True(updated.ContainsKey(Home + "second-feed"));
            Assert.Equal(Home + "new.png", (await fixture.Images.FaviconAsync(new(Feed, Home)))?.Url);
            Assert.Equal([Home + "saved.png", Home, Home + "new.png"], fixture.Requests);
        }
        finally { releaseMetadata.TrySetResult(); }
    }

    [Fact]
    public async Task MetadataRefreshDuringAnOlderFaviconReplacementIsNotDropped()
    {
        int pages = 0;
        var downloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var available = new TaskCompletionSource<FeedIconImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/")
                return HtmlResponse($"<link rel='icon' href='/{(++pages == 1 ? "middle" : "new")}.png'>");
            if (request.RequestUri.AbsolutePath == "/middle.png")
            {
                downloading.TrySetResult();
                await release.Task.WaitAsync(ct);
            }
            return Response(HttpStatusCode.OK, Image);
        });
        await fixture.ImageDatabase.SaveHomePageFaviconAsync(Home, Home + "saved.png");
        fixture.Images.FaviconDidBecomeAvailable += (_, image) =>
        {
            if (image.Image.Url == Home + "new.png") available.TrySetResult(image);
        };
        try
        {
            Assert.Equal(Home + "saved.png", (await fixture.Images.FaviconAsync(new(Feed, Home)))?.Url);
            await downloading.Task.WaitAsync(TimeSpan.FromSeconds(10));
            fixture.Clock.Advance(TimeSpan.FromDays(7));
            Assert.NotNull(await fixture.Metadata.GetMetadataAsync(Home));
            release.TrySetResult();
            Assert.Equal(Home + "new.png", (await available.Task.WaitAsync(TimeSpan.FromSeconds(10))).Image.Url);
            Assert.Equal(Home + "new.png", fixture.ImageDatabase.FaviconUrl(Home));
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task DeclaredFaviconsCannotReplaceAnotherFeedsHomepageMapping()
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/" ? HtmlResponse("") : Response(HttpStatusCode.OK, Image)));
        await fixture.ImageDatabase.SaveHomePageFaviconAsync(Home, Home + "saved.png");
        Assert.Equal(Home + "own.png", (await fixture.Images.FaviconAsync(new(Feed, Home, FaviconUrl: Home + "own.png")))?.Url);
        Assert.Equal(Home + "saved.png", fixture.ImageDatabase.FaviconUrl(Home));
        Assert.Equal(Home + "saved.png", (await fixture.Images.FaviconAsync(new(Home + "second-feed", Home)))?.Url);
    }

    [Fact]
    public async Task FailedBetterFaviconCandidatesKeepTheSavedFaviconAndDoNotTryWorseCandidates()
    {
        var metadataStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/")
            {
                metadataStarted.TrySetResult();
                return Task.FromResult(HtmlResponse("<link rel='icon' href='/missing.png'><link rel='icon' href='/saved.png'><link rel='icon' href='/worse.png'>"));
            }
            return Task.FromResult(request.RequestUri.AbsolutePath == "/saved.png"
                ? Response(HttpStatusCode.OK, Image) : Response(HttpStatusCode.NotFound));
        });
        await fixture.ImageDatabase.SaveHomePageFaviconAsync(Home, Home + "saved.png");
        Assert.Equal(Home + "saved.png", (await fixture.Images.FaviconAsync(new(Feed, Home)))?.Url);
        await metadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!fixture.ImageDatabase.RecentlyFailed(Home + "missing.png"))
            await Task.Delay(10, timeout.Token);
        await fixture.Images.DisposeAsync();
        Assert.Equal(Home + "saved.png", fixture.ImageDatabase.FaviconUrl(Home));
        Assert.False(fixture.ImageDatabase.HomePageHasNoFavicon(Home));
        Assert.Equal([Home + "saved.png", Home, Home + "missing.png"], fixture.Requests);
    }

    [Fact]
    public async Task CachedHomepageFailureDoesNotPreventRootFaviconFallback()
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/"
            ? Response(HttpStatusCode.Forbidden) : Response(HttpStatusCode.OK, Image)));
        Assert.Null(await fixture.Metadata.GetMetadataAsync(Home));
        Assert.Null(await fixture.Images.IconAsync(new(Feed, Home)));

        var image = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(new(Feed, Home)));

        Assert.Equal(Home + "favicon.ico", image.Url);
        Assert.Equal([Home, Home + "favicon.ico"], fixture.Requests);
    }

    [Fact]
    public async Task UnavailableMetadataDoesNotPersistAnEmptyFaviconCandidateList()
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(Response(
            request.RequestUri!.AbsolutePath == "/" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NotFound)));

        Assert.Null(await fixture.Images.FaviconAsync(new(Feed, Home)));

        Assert.Equal([Home, Home + "favicon.ico"], fixture.Requests);
        Assert.False(fixture.ImageDatabase.HomePageHasNoFavicon(Home));
    }

    [Fact]
    public async Task ExhaustedExplicitFaviconCandidatesPersistTheNoFaviconVerdict()
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/" => HtmlResponse("<link rel='icon' href='/missing.png'><link rel='icon' href='/also-missing.png'>"),
            _ => Response(HttpStatusCode.NotFound)
        }));
        Assert.Null(await fixture.Images.FaviconAsync(new(Feed, Home)));
        Assert.Equal([Home, Home + "missing.png", Home + "also-missing.png", Home + "favicon.ico"], fixture.Requests);
        Assert.Null(fixture.ImageDatabase.FaviconUrl(Home));
        Assert.True(fixture.ImageDatabase.HomePageHasNoFavicon(Home));
    }

    [Fact]
    public async Task AnEarlierTransientCandidatePreventsTheNoFaviconVerdictWhenLaterCandidatesFailDefinitively()
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/" => HtmlResponse("<link rel='icon' href='/waiting.png'><link rel='icon' href='/missing.png'>"),
            "/waiting.png" => Response(HttpStatusCode.InternalServerError),
            _ => Response(HttpStatusCode.NotFound)
        }));
        Assert.Null(await fixture.Images.FaviconAsync(new(Feed, Home)));
        Assert.Equal([Home, Home + "waiting.png", Home + "missing.png", Home + "favicon.ico"], fixture.Requests);
        Assert.Null(fixture.ImageDatabase.FaviconUrl(Home));
        Assert.False(fixture.ImageDatabase.HomePageHasNoFavicon(Home));
    }

    [Fact]
    public async Task DefaultOnlyFailureExpiresAndRetriesAfterFiveDays()
    {
        int iconCalls = 0;
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/"
            ? HtmlResponse("") : Response(++iconCalls == 1 ? HttpStatusCode.NotFound : HttpStatusCode.OK, iconCalls > 1 ? Image : [])));
        Assert.Null(await fixture.Images.FaviconAsync(new(Feed, Home)));
        Assert.True(fixture.ImageDatabase.HomePageHasNoFavicon(Home));
        fixture.Clock.Advance(TimeSpan.FromDays(5) - TimeSpan.FromSeconds(1));
        Assert.Null(await fixture.Images.FaviconAsync(new(Feed, Home)));
        Assert.Equal(1, iconCalls);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.NotNull(await fixture.Images.FaviconAsync(new(Feed, Home)));
        Assert.Equal(2, iconCalls);
        Assert.False(fixture.ImageDatabase.HomePageHasNoFavicon(Home));
    }

    [Fact]
    public async Task TransientDefaultFailureDoesNotPersistANoFaviconVerdict()
    {
        int calls = 0;
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/"
            ? HtmlResponse("") : Response(++calls == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK, calls > 1 ? Image : [])));
        Assert.Null(await fixture.Images.FaviconAsync(new(Feed, Home)));
        Assert.False(fixture.ImageDatabase.HomePageHasNoFavicon(Home));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(Home + "favicon.ico"));
        fixture.Clock.Advance(TimeSpan.FromMinutes(37));
        Assert.NotNull(await fixture.Images.FaviconAsync(new(Feed, Home)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeclaredIconWinsWithoutAnEarlyHomepageFallbackOrSavingADiscoveredMapping(bool hasDiscoveredIcon)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (request, ct) =>
        {
            Assert.Equal("/declared.png", request.RequestUri!.AbsolutePath);
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Response(HttpStatusCode.OK, Image);
        });
        if (hasDiscoveredIcon) await fixture.ImageDatabase.SaveHomePageIconAsync(Home, Home + "old.png");
        var pending = fixture.Images.IconAsync(new(Feed, Home, IconUrl: Home + "declared.png"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(pending.IsCompleted);
        Assert.Single(fixture.Requests);
        release.TrySetResult();
        Assert.Equal(Home + "declared.png", (await pending)?.Url);
        Assert.Equal(hasDiscoveredIcon ? Home + "old.png" : null, fixture.ImageDatabase.HomePageIconUrl(Home));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavedHomepageIconsStayAvailableWhileCheckingForAReplacement(bool replacementLoads)
    {
        var metadataStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseMetadata = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var upgraded = new TaskCompletionSource<FeedIconImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/")
            {
                metadataStarted.TrySetResult();
                await releaseMetadata.Task.WaitAsync(ct);
                return HtmlResponse("<link rel='apple-touch-icon' sizes='180x180' href='/new.png'>");
            }
            return Response(request.RequestUri.AbsolutePath == "/saved.png" || replacementLoads
                ? HttpStatusCode.OK : HttpStatusCode.NotFound, Image);
        });
        var feed = new FeedImageSource(Feed, Home);
        await fixture.ImageDatabase.SaveHomePageIconAsync(Home, Home + "saved.png");
        fixture.Images.FeedIconDidBecomeAvailable += (_, image) => upgraded.TrySetResult(image);
        try
        {
            var saved = await fixture.Images.IconAsync(feed).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(Home + "saved.png", saved?.Url);
            await metadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(upgraded.Task.IsCompleted);
            releaseMetadata.TrySetResult();
            if (replacementLoads)
            {
                var replacement = await upgraded.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(feed, replacement.Feed);
                Assert.Equal(Home + "new.png", replacement.Image.Url);
                Assert.Equal(replacement.Image.Url, fixture.ImageDatabase.HomePageIconUrl(Home));
            }
            else
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!fixture.ImageDatabase.RecentlyFailed(Home + "new.png"))
                    await Task.Delay(10, timeout.Token);
                await fixture.Images.DisposeAsync();
                Assert.Equal(Home + "saved.png", fixture.ImageDatabase.HomePageIconUrl(Home));
                Assert.False(upgraded.Task.IsCompleted);
                Assert.True(File.Exists(saved!.Path));
            }
        }
        finally { releaseMetadata.TrySetResult(); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MissingHomepageIconsAreCheckedAgainWhenMetadataRefreshes(bool declared, bool ownRecovers)
    {
        int pages = 0, own = 0;
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/" => HtmlResponse(++pages == 1 ? "" : "<link rel='apple-touch-icon' sizes='180x180' href='/touch.png'>"),
            "/own.png" => Response(++own > 1 && ownRecovers ? HttpStatusCode.OK : HttpStatusCode.NotFound, Image),
            "/touch.png" => Response(HttpStatusCode.OK, Image),
            _ => throw new InvalidOperationException("Unexpected missing-icon request.")
        }));
        var feed = new FeedImageSource(Feed, Home, IconUrl: declared ? Home + "own.png" : null);
        Assert.Null(await fixture.Images.IconAsync(feed));
        var available = new TaskCompletionSource<FeedIconImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Images.FeedIconDidBecomeAvailable += (_, image) => available.TrySetResult(image);
        fixture.Clock.Advance(TimeSpan.FromDays(7));
        Assert.NotNull(await fixture.Metadata.GetMetadataAsync(Home));
        var discovered = await available.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(feed, discovered.Feed);
        Assert.Equal(Home + (ownRecovers ? "own.png" : "touch.png"), discovered.Image.Url);
        Assert.Equal(ownRecovers ? null : Home + "touch.png", fixture.ImageDatabase.HomePageIconUrl(Home));
        Assert.Equal(2, pages);
        if (declared) Assert.Equal(2, own);
        if (ownRecovers) Assert.DoesNotContain(Home + "touch.png", fixture.Requests);
    }

    [Fact]
    public async Task MetadataRefreshDuringAnOlderHomepageIconDownloadIsNotDropped()
    {
        int pages = 0;
        var downloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var available = new TaskCompletionSource<FeedIconImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/")
                return HtmlResponse($"<link rel='apple-touch-icon' sizes='180x180' href='/{(++pages == 1 ? "middle" : "new")}.png'>");
            if (request.RequestUri.AbsolutePath == "/middle.png")
            {
                downloading.TrySetResult();
                await release.Task.WaitAsync(ct);
            }
            return Response(HttpStatusCode.OK, Image);
        });
        await fixture.ImageDatabase.SaveHomePageIconAsync(Home, Home + "saved.png");
        fixture.Metadata.MetadataAvailable += (_, metadata) =>
        {
            if (metadata.BestHomePageIconUrl() == Home + "new.png") refreshed.TrySetResult();
        };
        fixture.Images.FeedIconDidBecomeAvailable += (_, image) =>
        {
            if (image.Image.Url == Home + "new.png") available.TrySetResult(image);
        };
        try
        {
            Assert.Equal(Home + "saved.png", (await fixture.Images.IconAsync(new(Feed, Home)))?.Url);
            await downloading.Task.WaitAsync(TimeSpan.FromSeconds(10));
            fixture.Clock.Advance(TimeSpan.FromDays(7));
            Assert.NotNull(await fixture.Metadata.GetMetadataAsync(Home));
            await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            release.TrySetResult();
            Assert.Equal(Home + "new.png", (await available.Task.WaitAsync(TimeSpan.FromSeconds(10))).Image.Url);
            Assert.Equal(Home + "new.png", fixture.ImageDatabase.HomePageIconUrl(Home));
        }
        finally { release.TrySetResult(); }
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.OK)]
    public async Task FailedDeclaredIconsUseSavedHomepageIconsWithoutLoadingHomepageMetadata(HttpStatusCode status)
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/declared.png" => Response(status, "<html>Not an image</html>"u8.ToArray()),
            "/saved.png" => Response(HttpStatusCode.OK, Image),
            _ => throw new InvalidOperationException("Homepage metadata must not delay the saved icon.")
        }));
        Assert.NotNull(await fixture.Images.IconAsync(new(Feed, Home, IconUrl: Home + "saved.png")));
        await fixture.ImageDatabase.SaveHomePageIconAsync(Home, Home + "saved.png");
        var image = await fixture.Images.IconAsync(new(Feed, Home, IconUrl: Home + "declared.png"));
        Assert.Equal(Home + "saved.png", image?.Url);
        Assert.Equal([Home + "saved.png", Home + "declared.png"], fixture.Requests);
        Assert.Equal(Home + "saved.png", fixture.ImageDatabase.HomePageIconUrl(Home));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.OK)]
    public async Task DefinitivelyFailedDeclaredIconUsesHomepageMetadata(HttpStatusCode failure)
    {
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/declared.png" => Response(failure),
            "/" => HtmlResponse("<link rel='apple-touch-icon' sizes='180x180' href='/touch.png'>"),
            "/touch.png" => Response(HttpStatusCode.OK, Image),
            _ => throw new InvalidOperationException("Unexpected URL.")
        }));
        Assert.Equal(Home + "touch.png", (await fixture.Images.IconAsync(new(Feed, Home, IconUrl: Home + "declared.png")))?.Url);
        Assert.Equal(Home + "touch.png", fixture.ImageDatabase.HomePageIconUrl(Home));
        Assert.True(fixture.ImageDatabase.RecentlyFailed(Home + "declared.png"));
    }

    [Theory]
    [InlineData(false, HttpStatusCode.OK)]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.InternalServerError)]
    [InlineData(true, HttpStatusCode.InternalServerError)]
    public async Task WaitingFeedIconsUseHomepageFallbackAndRecoverAfterNetworkChanges(bool declared, HttpStatusCode failure)
    {
        int requests = 0;
        const string icon = Home + "declared.png";
        await using var fixture = new Fixture((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/declared.png" => Response(++requests == 1 ? failure : HttpStatusCode.OK, requests == 1 ? "<html>Login</html>"u8.ToArray() : Image),
            "/" => HtmlResponse("<link rel='apple-touch-icon' sizes='180x180' href='/touch.png'>"),
            "/touch.png" => Response(HttpStatusCode.OK, Image),
            _ => throw new InvalidOperationException("Unexpected URL.")
        }));
        if (!declared) await fixture.ImageDatabase.SaveHomePageIconAsync(Home, icon);
        var feed = new FeedImageSource(Feed, Home, IconUrl: declared ? icon : null);
        Assert.Equal(Home + "touch.png", (await fixture.Images.IconAsync(feed))?.Url);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(icon));
        Assert.Equal(3, fixture.Requests.Count);
        Assert.Equal(Home + "touch.png", (await fixture.Images.IconAsync(feed))?.Url);
        Assert.Equal(Home + "touch.png", fixture.ImageDatabase.HomePageIconUrl(Home));
        Assert.Equal(3, fixture.Requests.Count);
        Assert.Equal(Home + "touch.png", (await fixture.Images.IconAsync(feed))?.Url);
        Assert.Equal(3, fixture.Requests.Count);
        fixture.Images.DownloadedImages.NetworkStatusChanged(null, true);
        Assert.Equal(icon, (await fixture.Images.IconAsync(feed with { IconUrl = icon }))?.Url);
        Assert.Equal(Home + "touch.png", fixture.ImageDatabase.HomePageIconUrl(Home));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(icon));
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task EmptySuccessIsAPersistentImageFailure()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK)));
        await fixture.ImageDatabase.SaveHomePageFaviconAsync(Home, null);
        Assert.Null(await fixture.Images.FaviconAsync(new(Feed, Home, Home + "empty.png")));
        Assert.True(fixture.ImageDatabase.RecentlyFailed(Home + "empty.png"));
        Assert.Null(await fixture.Images.FaviconAsync(new(Feed, Home, Home + "empty.png")));
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task UndecodableSuccessIsLoggedAndRetriesAfterTheCooldown()
    {
        int calls = 0;
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK,
            ++calls == 1 ? "<html>not an image</html>"u8.ToArray() : Image)));
        await fixture.ImageDatabase.SaveHomePageFaviconAsync(Home, null);
        var source = new FeedImageSource(Feed, Home, Home + "bad.png");
        Assert.Null(await fixture.Images.FaviconAsync(source));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(source.FaviconUrl!));
        Assert.False(Directory.Exists(fixture.CacheDirectory));
        var failure = Assert.Single(fixture.Activity.CompletedActivities);
        Assert.Equal(ActivityState.Failed, failure.State);
        Assert.Contains("HTTP 200", Assert.IsType<InvalidDataException>(failure.Error).Message);
        Assert.Null(await fixture.Images.FaviconAsync(source));
        Assert.Equal(1, calls);
        fixture.Clock.Advance(TimeSpan.FromMinutes(37) - TimeSpan.FromSeconds(1));
        Assert.Null(await fixture.Images.FaviconAsync(source));
        Assert.Equal(1, calls);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.NotNull(await fixture.Images.FaviconAsync(source));
        Assert.Equal(2, calls);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(source.FaviconUrl!));
    }

    [Fact]
    public async Task FaviconRepresentationsReplaceTheirLargeDiskSources()
    {
        var original = Bitmap(192, 96);
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, original)), maxPixelSize: 48);
        var source = new FeedImageSource(Feed, Home, Home + "large.bmp");
        var image = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(source));
        AssertPngSize(image.Data, 48, 24);
        Assert.Equal(image.Data, await File.ReadAllBytesAsync(image.Path));
        Assert.False(File.Exists(fixture.NativePath(source.FaviconUrl!)));
        Assert.Equal(ActivityLogger.DataSizeMessage(original.LongLength), Assert.Single(fixture.Activity.CompletedActivities).CompletionMessage);
        Assert.Equal(Home, Assert.Single(fixture.Activity.CompletedActivities).Detail);
        fixture.Images.EmptyCache();
        var cached = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(source));
        Assert.Equal(image.Data, cached.Data);
        Assert.Single(fixture.Requests);
        Assert.Single(fixture.Activity.CompletedActivities);
    }

    [Fact]
    public async Task FaviconsReuseThumbnailDownloadsButFullSizeReadersRefetchTheOriginal()
    {
        var original = Bitmap(192, 96);
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, original)), maxPixelSize: 48);
        string url = Home + "legacy.bmp";
        var source = Assert.IsType<DownloadedImage>(await fixture.Thumbnails.SourceAsync(url));
        var image = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(new(Feed, Home, url)));
        AssertPngSize(image.Data, 48, 24);
        Assert.NotEqual(source.Path, image.Path);
        Assert.Equal(image.Data, await File.ReadAllBytesAsync(image.Path));
        Assert.False(File.Exists(source.Path));
        Assert.Single(fixture.Requests);
        Assert.Null(Assert.Single(fixture.Activity.CompletedActivities).Error);
        var fullSize = Assert.IsType<DownloadedImage>(await fixture.Thumbnails.FullSizeImageAsync(url));
        Assert.Equal(original, fullSize.Data);
        Assert.Equal(original, await File.ReadAllBytesAsync(fullSize.Path));
        Assert.Equal(image.Data, await File.ReadAllBytesAsync(image.Path));
        Assert.True(Assert.Single(await fixture.ImageDatabase.FetchDownloadedImageUsageByLeastRecentAccessAsync()).IsIcon);
        Assert.Equal(2, fixture.Requests.Count);
        Assert.Equal(2, fixture.Activity.CompletedActivities.Count);
        Assert.All(fixture.Activity.CompletedActivities, activity => Assert.Null(activity.Error));
    }

    [Fact]
    public async Task CorruptDiskImageIsDiscardedAndReplacedByARealImage()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Image)), maxPixelSize: 48);
        var source = new FeedImageSource(Feed, Home, Home + "cached.png");
        var first = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(source));
        await File.WriteAllBytesAsync(first.Path, "corrupt cached bytes"u8.ToArray());
        await fixture.Images.DownloadedImages.DeleteDerivedImageDataAsync(source.FaviconUrl!, "48-Png");
        fixture.Images.EmptyCache();
        fixture.Clock.Advance(TimeSpan.FromHours(1));
        var repaired = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(source));
        Assert.Equal(Image, repaired.Data);
        Assert.Equal(Image, await File.ReadAllBytesAsync(first.Path));
        Assert.Equal(2, fixture.Requests.Count);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(source.FaviconUrl!));
    }

    [Fact]
    public async Task RasterBytesAtAnSvgUrlDoNotProduceASvgDisplayPath()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Image)));
        var image = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(new(Feed, Home, Home + "raster.svg")));
        Assert.Equal("", Path.GetExtension(image.Path));
        Assert.Equal(fixture.NativePath(Home + "raster.svg"), image.Path);
        Assert.Equal(Image, image.Data);
    }

    [Theory]
    [InlineData("cached.png", ".png")]
    [InlineData("cached.svg", ".svg")]
    [InlineData("cached.svg", ".image")]
    [InlineData("cached", ".image")]
    public async Task RetiredLegacyFaviconFilesAreNotReintroducedIntoTheSharedCache(string name, string extension)
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Image)));
        string url = Home + name;
        string legacy = fixture.LegacyPath(url, extension);
        Directory.CreateDirectory(fixture.LegacyDirectory);
        await File.WriteAllBytesAsync(legacy, Image);
        var image = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(new(Feed, Home, url)));
        Assert.Equal(fixture.NativePath(url), image.Path);
        Assert.Equal(Image, await File.ReadAllBytesAsync(image.Path));
        Assert.Equal(Image, await File.ReadAllBytesAsync(legacy));
        Assert.Single(fixture.Requests);
        await fixture.ReopenImagesAsync();
        Assert.Equal(Image, (await fixture.Images.FaviconAsync(new(Feed, Home, url)))?.Data);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task SharedSourceEntriesTakePrecedenceOverRetiredLegacyFiles()
    {
        await using var fixture = new Fixture((_, _) => throw new InvalidOperationException("No network access is expected."));
        string url = Home + "cached.png";
        Directory.CreateDirectory(Path.GetDirectoryName(fixture.NativePath(url))!);
        Directory.CreateDirectory(fixture.LegacyDirectory);
        await File.WriteAllBytesAsync(fixture.NativePath(url), Image);
        var legacy = Bitmap(16, 16);
        await File.WriteAllBytesAsync(fixture.LegacyPath(url, ".png"), legacy);
        var image = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(new(Feed, Home, url)));
        Assert.Equal(Image, image.Data);
        Assert.Equal(legacy, await File.ReadAllBytesAsync(fixture.LegacyPath(url, ".png")));
        Assert.Empty(fixture.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveredOwnIconsNotifyWithoutAnotherUiRequestAfterConnectivityReturns(bool holdFallback)
    {
        int iconRequests = 0;
        const string icon = Home + "own.png";
        var fallbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!holdFallback) releaseFallback.TrySetResult();
        await using var fixture = new Fixture(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/touch.png")
            {
                fallbackStarted.TrySetResult();
                await releaseFallback.Task.WaitAsync(ct);
            }
            return request.RequestUri!.AbsolutePath switch
            {
                "/own.png" => Response(++iconRequests == 1 ? HttpStatusCode.InternalServerError : HttpStatusCode.OK,
                    iconRequests == 1 ? [] : Image),
                "/" => HtmlResponse("<link rel='apple-touch-icon' sizes='180x180' href='/touch.png'>"),
                "/touch.png" => Response(HttpStatusCode.OK, Image),
                _ => throw new InvalidOperationException("Unexpected recovery request.")
            };
        });
        var feed = new FeedImageSource(Feed, Home, IconUrl: icon);
        var original = fixture.Images.IconAsync(feed);
        try
        {
            await fallbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (!holdFallback) Assert.Equal(Home + "touch.png", (await original)?.Url);
            var recovered = new TaskCompletionSource<FeedIconImage>(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Images.FeedIconDidBecomeAvailable += (_, image) => recovered.TrySetResult(image);
            fixture.Images.DownloadedImages.NetworkStatusChanged(null, true);
            fixture.Images.NetworkStatusChanged(null, true);
            var available = await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(feed, available.Feed);
            Assert.Equal(icon, available.Image.Url);
            Assert.Equal(2, iconRequests);
            releaseFallback.TrySetResult();
            Assert.Equal(holdFallback ? icon : Home + "touch.png", (await original)?.Url);
            Assert.Equal(Home + "touch.png", fixture.ImageDatabase.HomePageIconUrl(Home));
            Assert.Equal(icon, (await fixture.Images.IconAsync(feed))?.Url);
        }
        finally { releaseFallback.TrySetResult(); }
    }

    [Fact]
    public async Task IconsAndFaviconsShareOneNativeSourcePathAndDoNotCreateAFaviconFolder()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Image)));
        string url = Home + "shared.png";
        var results = await Task.WhenAll(
            fixture.Images.FaviconAsync(new(Feed, Home, FaviconUrl: url)),
            fixture.Images.IconAsync(new(Feed, Home, IconUrl: url)));
        Assert.Equal(fixture.NativePath(url), results[0]?.Path);
        Assert.Equal(fixture.NativePath(url), results[1]?.Path);
        Assert.False(Directory.Exists(Path.Combine(fixture.CacheDirectory, "Favicons")));
        Assert.Equal(Image, await File.ReadAllBytesAsync(results[0]!.Path));
        Assert.Equal(Image, await File.ReadAllBytesAsync(results[1]!.Path));
        Assert.Single(fixture.Requests);
        await fixture.ReopenImagesAsync();
        Assert.Equal(results[0]!.Path, (await fixture.Images.FaviconAsync(new(Feed, Home, url)))?.Path);
        Assert.Equal(results[1]!.Path, (await fixture.Images.IconAsync(new(Feed, Home, IconUrl: url)))?.Path);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task SharedSourceWriteFailureDoesNotPublishAFaviconMappingOrChangeRetiredFiles()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Image)));
        await fixture.ImageDatabase.SaveHomePageFaviconAsync(Home, null);
        string url = Home + "cached.png";
        Directory.CreateDirectory(fixture.LegacyDirectory);
        Directory.CreateDirectory(fixture.CacheDirectory);
        await File.WriteAllBytesAsync(fixture.LegacyPath(url, ".png"), Image);
        Directory.CreateDirectory(fixture.NativePath(url));
        Assert.Null(await fixture.Images.FaviconAsync(new(Feed, Home, url)));
        Assert.Null(await fixture.Images.FaviconAsync(new(Feed, Home, url)));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
        Assert.Equal(Image, await File.ReadAllBytesAsync(fixture.LegacyPath(url, ".png")));
        Assert.Null(fixture.ImageDatabase.FaviconUrl(Home));
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task MemoryHitsRepairMissingScaledIconsByRefetchingTheirSource()
    {
        var original = Bitmap(192, 96);
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, original)), maxPixelSize: 48);
        var source = new FeedImageSource(Feed, Home, Home + "cached.png");
        var first = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(source));
        File.Delete(first.Path);
        fixture.Clock.Advance(TimeSpan.FromHours(1));
        var restored = Assert.IsType<DownloadedImage>(await fixture.Images.FaviconAsync(source));
        Assert.Equal(first.Path, restored.Path);
        AssertPngSize(restored.Data, 48, 24);
        Assert.Equal(restored.Data, await File.ReadAllBytesAsync(restored.Path));
        Assert.False(File.Exists(fixture.NativePath(source.FaviconUrl!)));
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Fact]
    public async Task DisposalDrainsOperationsWaitingForHtmlMetadata()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Unreachable");
        });
        var pending = fixture.Images.FaviconAsync(new(Feed, Home));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await fixture.Images.DisposeAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.False(fixture.ImageDatabase.HomePageHasNoFavicon(Home));
        await fixture.Metadata.DisposeAsync();
        Assert.False(await fixture.HtmlDatabase.RecentlyFailedAsync(Home));
    }

    [Fact]
    public async Task ThumbnailSourceKeepsOriginalFullSizeBytesForTheReaderAndNativeDecoding()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Native thumbnail decoding requires Windows.");
        var original = Bitmap(1600, 800);
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, original)));
        const string url = Home + "photo.bmp";
        var source = Assert.IsType<DownloadedImage>(await fixture.Thumbnails.SourceAsync(url,
            activityDetail: "Article title"));
        Assert.Equal(Path.Combine(fixture.CacheDirectory, "DownloadedImages", url.Md5Hex()), source.Path);
        Assert.Equal(original, source.Data);
        Assert.Equal((1600u, 800u), WindowsImage.LargestFramePixelSize(source.Data));
        Assert.Equal(source.Data, await File.ReadAllBytesAsync(source.Path));
        Assert.Single(fixture.Requests);
        Assert.False(Directory.Exists(Path.Combine(fixture.CacheDirectory, "Thumbnails")));
        Assert.False(Directory.Exists(Path.Combine(fixture.CacheDirectory, "LargeThumbnails")));
        var loggedDownload = Assert.Single(fixture.Activity.CompletedActivities);
        Assert.Equal("Article title", loggedDownload.Detail);
        Assert.Null(loggedDownload.Error);
        fixture.NetworkAllowed = false;
        Assert.Equal(source.Data, (await fixture.Thumbnails.SourceAsync(url))?.Data);
        Assert.Same(loggedDownload, Assert.Single(fixture.Activity.CompletedActivities));
    }

    [Theory]
    [InlineData(200, false)]
    [InlineData(404, false)]
    [InlineData(503, false)]
    [InlineData(200, true)]
    public async Task ThumbnailDownloadsLogTheirLifecycleAndFeedArticleContext(int status, bool unreadable)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (_, ct) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Response((HttpStatusCode)status, unreadable ? "<html>Login</html>"u8.ToArray() : Bitmap(128, 128));
        });
        const string url = Home + "thumbnail-activity.bmp";
        fixture.Activity.LogCompletedActivity(ActivityOwner.FeedImageDownloader, ActivityKind.DownloadFeedImage(Home + "existing"));
        var detail = ThumbnailDownloader.ActivityDetail("Feed name", "Article title");
        var pending = fixture.Thumbnails.SourceAsync(url, activityDetail: detail);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(fixture.Activity.PendingActivities);
            var running = Assert.Single(fixture.Activity.RunningActivities);
            Assert.Equal("- Feed name: \u201cArticle title\u201d", running.Detail);
            Assert.Single(fixture.Activity.CompletedActivities);
        }
        finally { release.TrySetResult(); }
        var result = await pending;
        var logged = Assert.Single(fixture.Activity.CompletedActivities, activity => activity.Owner.Equals(ActivityOwner.ThumbnailDownloader));
        Assert.Equal("- Feed name: \u201cArticle title\u201d", logged.Detail);
        Assert.NotNull(logged.StartDate);
        if (status == 200 && !unreadable)
        {
            Assert.NotNull(result);
            Assert.Null(logged.Error);
            Assert.Equal(2, fixture.Activity.CompletedActivities.Count);
        }
        else
        {
            Assert.Null(result);
            Assert.NotNull(logged.Error);
        }
        Assert.Empty(fixture.Activity.PendingActivities);
        Assert.Empty(fixture.Activity.RunningActivities);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task TimelineNetworkSourcesRespectThe25MiBLimitWithoutBlockingReaderImages(int extraBytes, bool accepted)
    {
        byte[] source = Bitmap(128, 128);
        Array.Resize(ref source, 25 * 1024 * 1024 + extraBytes);
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, source)));
        const string url = Home + "large-source.bmp";
        string? rejected = null;
        fixture.Thumbnails.DownloadFailed += (_, failed) => rejected = failed;
        Assert.Equal(accepted, await fixture.Thumbnails.SourceAsync(url) is not null);
        Assert.Equal(accepted, File.Exists(fixture.NativePath(url)));
        Assert.Equal(accepted ? null : url, rejected);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
        if (!accepted)
        {
            Assert.True(fixture.ImageDatabase.IsUnsuitableForThumbnail(url));
            Assert.Null(await fixture.Thumbnails.SourceAsync(url));
            Assert.Single(fixture.Requests);
            Assert.Empty(await fixture.ImageDatabase.FetchDownloadedImageUsageByLeastRecentAccessAsync());
        }
        var fullSize = Assert.IsType<DownloadedImage>(await fixture.Thumbnails.FullSizeImageAsync(url));
        Assert.Equal(source, fullSize.Data);
        Assert.Equal(accepted ? 1 : 2, fixture.Requests.Count);
        Assert.NotNull(await fixture.Thumbnails.SourceAsync(url));
    }

    [Fact]
    public async Task IconsHaveNoTimelineSourceByteLimit()
    {
        byte[] source = Bitmap(128, 128);
        Array.Resize(ref source, 25 * 1024 * 1024 + 1);
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, source)), maxPixelSize: 48);
        const string url = Home + "large-icon-source.bmp";
        var icon = Assert.IsType<DownloadedImage>(await fixture.Images.IconAsync(new(Feed, Home, IconUrl: url)));
        AssertPngSize(icon.Data, 48, 48);
        Assert.Equal(icon.Data, await File.ReadAllBytesAsync(icon.Path));
        Assert.Equal(ActivityLogger.DataSizeMessage(source.LongLength), Assert.Single(fixture.Activity.CompletedActivities).CompletionMessage);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task AThumbnailSizeRejectionStillAllowsTheSameUrlToBecomeAFeedIcon()
    {
        byte[] source = Bitmap(128, 128);
        Array.Resize(ref source, 25 * 1024 * 1024 + 1);
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, source)), maxPixelSize: 48);
        const string url = Home + "rejected-thumbnail-icon.bmp";
        Assert.Null(await fixture.Thumbnails.SourceAsync(url));
        Assert.True(fixture.ImageDatabase.IsUnsuitableForThumbnail(url));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
        var icon = Assert.IsType<DownloadedImage>(await fixture.Images.IconAsync(new(Feed, Home, IconUrl: url)));
        AssertPngSize(icon.Data, 48, 48);
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Fact]
    public async Task AReaderJoiningALimitedDownloadStillReceivesALargeSourceWithoutDuplicateHttp()
    {
        byte[] source = Bitmap(128, 128);
        Array.Resize(ref source, 25 * 1024 * 1024 + 1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (_, ct) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Response(HttpStatusCode.OK, source);
        });
        const string url = Home + "shared-large-source.bmp";
        var limited = fixture.Thumbnails.SourceAsync(url);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var reader = fixture.Images.DownloadedImages.FetchAsync(url, new(ActivityOwner.ThumbnailDownloader,
            ActivityKind.DownloadThumbnail(url), null, () => true), default);
        release.TrySetResult();
        Assert.Equal(source, (await reader).Image?.Data);
        Assert.Equal(source, (await limited)?.Data);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task AnimatedSourceRetainsEveryFrameWithoutTranscoding()
    {
        byte[] original = Convert.FromHexString("47494638396102000200800000FF00000000FF"
            + "21F904000A0000002C00000000020002000002040441100500"
            + "21F904000A0000002C00000000020002000002040CC33005003B");
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, original)));
        var source = Assert.IsType<DownloadedImage>(await fixture.Thumbnails.SourceAsync(Home + "animated.gif"));
        Assert.Equal(original, source.Data);
        Assert.Equal(original, await File.ReadAllBytesAsync(source.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnchangedSmallIconsReuseOriginalBytesWithoutADuplicateDiskCopy(bool favicon)
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Image)), maxPixelSize: 48);
        const string url = Home + "already-small.png";
        var feed = new FeedImageSource(Feed, Home, IconUrl: url, FaviconUrl: url);
        var image = Assert.IsType<DownloadedImage>(await (favicon ? fixture.Images.FaviconAsync(feed) : fixture.Images.IconAsync(feed)));
        Assert.Equal(Image, image.Data);
        Assert.Null(await fixture.Images.DownloadedImages.DerivedImageDataAsync(url, "48-Png"));
        await fixture.ReopenImagesAsync();
        Assert.Equal(Image, (await (favicon ? fixture.Images.FaviconAsync(feed) : fixture.Images.IconAsync(feed)))?.Data);
        Assert.Null(await fixture.Images.DownloadedImages.DerivedImageDataAsync(url, "48-Png"));
        Assert.Equal(Image, await File.ReadAllBytesAsync(image.Path));
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task ScaledIconsSurviveMemoryEvictionAndColdServicesWithoutRescaling()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Native icon decoding requires Windows.");
        await using var fixture = new Fixture((_, _) =>
            Task.FromResult(Response(HttpStatusCode.OK, Bitmap(1600, 800))), maxPixelSize: 48);
        const string url = Home + "scaled.bmp";
        var feed = new FeedImageSource(Feed, Home, IconUrl: url);
        var image = Assert.IsType<DownloadedImage>(await fixture.Images.IconAsync(feed));
        var scaled = await fixture.Images.DownloadedImages.DerivedImageDataAsync(url, "48-Png");
        Assert.Equal(image.Data, scaled);
        // A valid distinguishable representation proves hits do not silently rescale the original.
        var saved = Bitmap(40, 20);
        await File.WriteAllBytesAsync(image.Path, saved);
        fixture.Images.EmptyCache();
        Assert.Equal(saved, (await fixture.Images.IconAsync(feed))?.Data);
        await fixture.ReopenImagesAsync();
        Assert.Equal(saved, (await fixture.Images.IconAsync(feed))?.Data);
        Assert.False(File.Exists(fixture.NativePath(url)));
        Assert.Equal(saved, await File.ReadAllBytesAsync(image.Path));
        fixture.Clock.Advance(TimeSpan.FromDays(10));
        File.SetLastWriteTimeUtc(image.Path, fixture.Clock.GetUtcNow().AddDays(-10).UtcDateTime);
        await using var coldCache = new DownloadedImageCache(fixture.ImageDatabase, fixture.CacheDirectory,
            fixture.Downloader, fixture.Clock, networkAllowsUpdates: () => false);
        await using var coldImages = new FeedImageDownloader(fixture.ImageDatabase, fixture.Metadata, fixture.CacheDirectory,
            fixture.Downloader, fixture.Clock, maxPixelSize: 48, downloadedImages: coldCache);
        Assert.Equal(saved, (await coldImages.IconAsync(feed))?.Data);
        Assert.True(Assert.Single(await fixture.ImageDatabase.FetchDownloadedImageUsageByLeastRecentAccessAsync()).IsIcon);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task CorruptScaledIconsRefetchTheOriginalWithoutPoisoningTheUrl()
    {
        await using var fixture = new Fixture((_, _) =>
            Task.FromResult(Response(HttpStatusCode.OK, Bitmap(1600, 800))), maxPixelSize: 48);
        const string url = Home + "corrupt-scaled.bmp";
        var feed = new FeedImageSource(Feed, Home, IconUrl: url);
        var original = Assert.IsType<DownloadedImage>(await fixture.Images.IconAsync(feed));
        await File.WriteAllBytesAsync(original.Path, "invalid image"u8.ToArray());
        fixture.Images.EmptyCache();
        Assert.Equal(original.Data, (await fixture.Images.IconAsync(feed))?.Data);
        Assert.Equal(original.Data, await fixture.Images.DownloadedImages.DerivedImageDataAsync(url, "48-Png"));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Fact]
    public async Task FailedScaledIconWritesKeepTheOriginalAndAUsableNativePath()
    {
        var original = Bitmap(192, 96);
        string blockedPath = "";
        await using var fixture = new Fixture((_, _) =>
        {
            Directory.CreateDirectory(blockedPath);
            return Task.FromResult(Response(HttpStatusCode.OK, original));
        }, maxPixelSize: 48);
        const string url = Home + "blocked-scaled.bmp";
        blockedPath = fixture.NativePath(url) + "-48-Png";
        var image = Assert.IsType<DownloadedImage>(await fixture.Images.IconAsync(new(Feed, IconUrl: url)));
        AssertPngSize(image.Data, 48, 24);
        Assert.Equal(fixture.NativePath(url), image.Path);
        Assert.Equal(original, await File.ReadAllBytesAsync(image.Path));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(48, false)]
    [InlineData(48, true)]
    [InlineData(96, false)]
    [InlineData(96, true)]
    public async Task UnchangedScaledOnlyIconsPreserveFilesAndValidatorsWithoutAnnouncingReplacement(int size, bool validators)
    {
        var original = Bitmap(192, 96);
        int requests = 0, changes = 0;
        await using var fixture = new Fixture((request, _) =>
        {
            int count = Interlocked.Increment(ref requests);
            Assert.Equal(count > 1 && validators ? "\"scaled-v1\"" : "", request.Headers.IfNoneMatch.ToString());
            var response = Response(HttpStatusCode.OK, original);
            if (count == 1 && validators) response.Headers.TryAddWithoutValidation("ETag", "\"scaled-v1\"");
            return Task.FromResult(response);
        }, maxPixelSize: size);
        const string url = Home + "unchanged-scaled.bmp";
        var feed = new FeedImageSource(Feed, IconUrl: url);
        var image = Assert.IsType<DownloadedImage>(await fixture.Images.IconAsync(feed));
        Assert.False(File.Exists(fixture.NativePath(url)));
        var modified = File.GetLastWriteTimeUtc(image.Path);
        fixture.Images.DownloadedImages.DownloadedImageChanged += (_, _) => Interlocked.Increment(ref changes);
        fixture.Clock.Advance(TimeSpan.FromDays(40));
        fixture.Images.EmptyCache();
        Assert.Equal(image.Data, (await fixture.Images.IconAsync(feed))?.Data);
        await fixture.Images.DownloadedImages.WaitForRevalidationsAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(image.Data, await File.ReadAllBytesAsync(image.Path));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(image.Path));
        Assert.False(File.Exists(fixture.NativePath(url)));
        var validation = Assert.IsType<DownloadedImageValidation>(
            await fixture.ImageDatabase.FetchDownloadedImageValidationAsync(url));
        Assert.Equal(validators ? "\"scaled-v1\"" : null, validation.ConditionalGet?.ETag);
        Assert.True(validation.NextCheck > fixture.Clock.GetUtcNow());
        Assert.Equal(2, requests);
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task ChangedIconSourcesNotifyFeedsWhenTheirNativePathChanges()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Icon scaling requires Windows.");
        int requests = 0;
        byte[] original = Bitmap(1600, 800);
        await using var fixture = new Fixture((_, _) =>
        {
            var response = Response(HttpStatusCode.OK, Interlocked.Increment(ref requests) == 1 ? Bitmap(32, 32) : original);
            response.Headers.TryAddWithoutValidation("ETag", "\"icon\"");
            return Task.FromResult(response);
        }, maxPixelSize: 48);
        const string url = Home + "revalidated-source.bmp";
        var feed = new FeedImageSource(Feed, Home, IconUrl: url);
        var first = Assert.IsType<DownloadedImage>(await fixture.Images.IconAsync(feed));
        var available = new TaskCompletionSource<FeedIconImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Images.FeedIconDidBecomeAvailable += (_, update) => available.TrySetResult(update);
        fixture.Clock.Advance(TimeSpan.FromDays(10));
        fixture.Images.EmptyCache();
        Assert.NotNull(await fixture.Images.IconAsync(feed));
        await fixture.Images.DownloadedImages.WaitForRevalidationsAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var update = await available.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(feed, update.Feed);
        Assert.NotEqual(first.Path, update.Image.Path);
        Assert.Equal(update.Image.Data, await File.ReadAllBytesAsync(update.Image.Path));
        Assert.False(File.Exists(first.Path));
        Assert.Equal((48u, 24u), WindowsImage.LargestFramePixelSize(update.Image.Data));
        Assert.Equal(url, Assert.Single(await fixture.ImageDatabase.FetchDownloadedImageUsageByLeastRecentAccessAsync()).Url);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task ThumbnailSourcesAreReadFromDiskWithoutRetainingEncodedVariants()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Bitmap(128, 128))));
        const string url = Home + "updated-source.bmp";
        var first = Assert.IsType<DownloadedImage>(await fixture.Thumbnails.SourceAsync(url));
        var replacement = Bitmap(96, 96);
        await File.WriteAllBytesAsync(first.Path, replacement);
        fixture.NetworkAllowed = false;
        Assert.Equal(replacement, (await fixture.Thumbnails.SourceAsync(url))?.Data);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ChangedSourcesRebuildAndAnnounceFeedImagesEvenAfterMemoryEviction(bool evict, bool favicon)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Native icon decoding requires Windows.");
        int requests = 0;
        await using var fixture = new Fixture((_, _) =>
        {
            var response = Response(HttpStatusCode.OK,
                Interlocked.Increment(ref requests) == 1 ? Bitmap(128, 128) : Bitmap(1600, 800));
            response.Headers.TryAddWithoutValidation("ETag", "\"icon\"");
            return Task.FromResult(response);
        }, maxPixelSize: 48);
        const string url = Home + "changed-icon.bmp";
        var feed = new FeedImageSource(Feed, Home, IconUrl: url, FaviconUrl: url);
        var old = Assert.IsType<DownloadedImage>(await (favicon ? fixture.Images.FaviconAsync(feed) : fixture.Images.IconAsync(feed)));
        Assert.Equal((48u, 48u), WindowsImage.LargestFramePixelSize(old.Data));
        if (evict) fixture.Images.EmptyCache();
        var available = new TaskCompletionSource<DownloadedImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Images.ImageDidBecomeAvailable += (_, image) =>
        {
            if (image.Url == url) available.TrySetResult(image);
        };
        fixture.Clock.Advance(TimeSpan.FromDays(10));
        Assert.NotNull(await (favicon ? fixture.Images.IconAsync(feed) : fixture.Images.FaviconAsync(feed)));
        var fresh = await available.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((48u, 24u), WindowsImage.LargestFramePixelSize(fresh.Data));
        Assert.Equal(old.Path, fresh.Path);
        Assert.Equal(fresh.Data, (await (favicon ? fixture.Images.FaviconAsync(feed) : fixture.Images.IconAsync(feed)))?.Data);
        Assert.Equal(fresh.Data, await File.ReadAllBytesAsync(fresh.Path));
        Assert.False(File.Exists(fixture.NativePath(url)));
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task DownloadedSourceRecordsStoredDimensionsAndHttpValidators()
    {
        const string url = Home + "metadata.bmp";
        const string etag = "W/\"source-v1\"";
        const string modified = "Mon, 26 Oct 2026 12:00:00 GMT";
        await using var fixture = new Fixture((_, _) =>
        {
            var response = Response(HttpStatusCode.OK, Bitmap(1600, 800));
            response.Headers.TryAddWithoutValidation("ETag", etag);
            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=60");
            response.Content.Headers.TryAddWithoutValidation("Last-Modified", modified);
            return Task.FromResult(response);
        }, persistentMetadata: true);
        var source = Assert.IsType<DownloadedImage>(await fixture.Thumbnails.SourceAsync(url));
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fixture.ImageDatabase.DatabasePath, Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT url,pixelWidth,pixelHeight,lastAccessed,etag,lastModified,nextCheck FROM downloadedImage;";
        using var rows = command.ExecuteReader();
        Assert.True(rows.Read());
        Assert.Equal(url, rows.GetString(0));
        Assert.Equal(1600L, rows.GetInt64(1));
        Assert.Equal(800L, rows.GetInt64(2));
        Assert.Equal((fixture.Clock.GetUtcNow() - DateTimeOffset.UnixEpoch).TotalSeconds, rows.GetDouble(3));
        Assert.Equal(etag, rows.GetString(4));
        Assert.Equal(modified, rows.GetString(5));
        Assert.InRange(rows.GetDouble(6),
            (fixture.Clock.GetUtcNow().AddDays(2.4) - DateTimeOffset.UnixEpoch).TotalSeconds,
            (fixture.Clock.GetUtcNow().AddDays(3.6) - DateTimeOffset.UnixEpoch).TotalSeconds);
        Assert.False(rows.Read());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task IconAndFaviconReadsScheduleConditionalValidation(bool favicon, bool clearMemory)
    {
        int requests = 0;
        string? conditionalTag = null;
        await using var fixture = new Fixture((request, _) =>
        {
            if (Interlocked.Increment(ref requests) > 1)
            {
                conditionalTag = request.Headers.IfNoneMatch.ToString();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            }
            var response = Response(HttpStatusCode.OK, Bitmap(128, 128));
            response.Headers.TryAddWithoutValidation("ETag", "\"icon-v1\"");
            return Task.FromResult(response);
        });
        var feed = new FeedImageSource(Feed, Home, FaviconUrl: Home + "icon.bmp", IconUrl: Home + "icon.bmp");
        Task<DownloadedImage?> ReadAsync() => favicon ? fixture.Images.FaviconAsync(feed) : fixture.Images.IconAsync(feed);
        Assert.NotNull(await ReadAsync());
        fixture.Clock.Advance(TimeSpan.FromDays(10));
        if (clearMemory) fixture.Images.EmptyCache();
        Assert.NotNull(await ReadAsync());
        await fixture.Images.DownloadedImages.WaitForRevalidationsAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, requests);
        Assert.Equal("\"icon-v1\"", conditionalTag);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(feed.IconUrl!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CachedFeedIconsRemainAvailableDuringRevalidationRetryCooldown(bool clearMemory)
    {
        int requests = 0;
        await using var fixture = new Fixture((_, _) =>
        {
            var response = Response(++requests == 1 ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable,
                requests == 1 ? Bitmap(128, 128) : []);
            response.Headers.TryAddWithoutValidation("ETag", "\"icon-v1\"");
            return Task.FromResult(response);
        });
        const string url = Home + "icon.bmp";
        var feed = new FeedImageSource(Feed, Home, IconUrl: url);
        var original = Assert.IsType<DownloadedImage>(await fixture.Images.IconAsync(feed));
        fixture.Clock.Advance(TimeSpan.FromDays(10));
        Assert.NotNull(await fixture.Images.IconAsync(feed));
        await fixture.Images.DownloadedImages.WaitForRevalidationsAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(fixture.Images.DownloadedImages.IsWaitingToRetry(url));
        if (clearMemory) fixture.Images.EmptyCache();
        var cached = Assert.IsType<DownloadedImage>(await fixture.Images.IconAsync(feed));
        Assert.Equal(original.Data, cached.Data);
        Assert.Equal(2, requests);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WarmIconsSaveAccessDatesAtMostOnceADay(bool favicon)
    {
        await using var fixture = new Fixture((_, _) =>
            Task.FromResult(Response(HttpStatusCode.OK, Bitmap(128, 128))));
        var feed = new FeedImageSource(Feed, Home, FaviconUrl: Home + "icon.bmp", IconUrl: Home + "icon.bmp");
        Task<DownloadedImage?> ReadAsync() => favicon ? fixture.Images.FaviconAsync(feed) : fixture.Images.IconAsync(feed);
        var image = await ReadAsync();
        Assert.NotNull(image);
        var saved = fixture.Clock.GetUtcNow();
        fixture.Clock.Advance(TimeSpan.FromHours(23));
        Assert.Same(image, await ReadAsync());
        Assert.Equal(saved, Assert.Single(await fixture.ImageDatabase.FetchDownloadedImageUsageByLeastRecentAccessAsync()).LastAccessed);
        fixture.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Same(image, await ReadAsync());
        Assert.Equal(fixture.Clock.GetUtcNow(),
            Assert.Single(await fixture.ImageDatabase.FetchDownloadedImageUsageByLeastRecentAccessAsync()).LastAccessed);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedSourcesArePromotedToIconsBeforeTheDailyAccessThrottleExpires(bool favicon)
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Bitmap(128, 128))));
        const string url = Home + "promoted.bmp";
        Assert.NotNull(await fixture.Thumbnails.SourceAsync(url));
        var original = Assert.Single(await fixture.ImageDatabase.FetchDownloadedImageUsageByLeastRecentAccessAsync());
        Assert.False(original.IsIcon);
        var feed = new FeedImageSource(Feed, Home, FaviconUrl: url, IconUrl: url);
        Assert.NotNull(favicon ? await fixture.Images.FaviconAsync(feed) : await fixture.Images.IconAsync(feed));
        var promoted = Assert.Single(await fixture.ImageDatabase.FetchDownloadedImageUsageByLeastRecentAccessAsync());
        Assert.True(promoted.IsIcon);
        Assert.Equal(original.LastAccessed, promoted.LastAccessed);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(32, 32)]
    [InlineData(1000, 64)]
    public async Task StoredSourceDimensionsPreventThumbnailRetriesWithoutSuppressingFeedIcons(int width, int height)
    {
        var original = Bitmap(width, height);
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, original)));
        const string url = Home + "small.bmp";
        Assert.NotNull(await fixture.Thumbnails.SourceAsync(url));
        Assert.True(fixture.ImageDatabase.IsUnsuitableForThumbnail(url));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
        Assert.Null(await fixture.Thumbnails.SourceAsync(url));
        Assert.Single(fixture.Requests);
        Assert.NotNull(await fixture.Images.IconAsync(new(Feed, Home, IconUrl: url)));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
    }

    [Fact]
    public async Task IconAndThumbnailConsumersShareOneSourceAndCancelTheirWaitsIndependently()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Native image decoding requires Windows.");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = Bitmap(1600, 800);
        await using var fixture = new Fixture(async (_, ct) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Response(HttpStatusCode.OK, original);
        }, maxPixelSize: 64);
        const string url = Home + "shared-source.bmp";
        using var cancellation = new CancellationTokenSource();
        var canceled = fixture.Thumbnails.SourceAsync(url, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var large = fixture.Thumbnails.SourceAsync(url);
        var fullSize = fixture.Thumbnails.FullSizeImageAsync(url);
        var icon = fixture.Images.IconAsync(new(Feed, Home, IconUrl: url));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        release.TrySetResult();
        var largeImage = Assert.IsType<DownloadedImage>(await large);
        var iconImage = Assert.IsType<DownloadedImage>(await icon);
        Assert.NotEqual(largeImage.Path, iconImage.Path);
        Assert.Equal((1600u, 800u), WindowsImage.LargestFramePixelSize(largeImage.Data));
        Assert.Equal(original, largeImage.Data);
        Assert.Equal(original, Assert.IsType<DownloadedImage>(await fullSize).Data);
        Assert.Equal((64u, 32u), WindowsImage.LargestFramePixelSize(iconImage.Data));
        Assert.False(File.Exists(largeImage.Path));
        var files = Directory.GetFiles(Path.Combine(fixture.CacheDirectory, "DownloadedImages"));
        Assert.Equal(iconImage.Path, Assert.Single(files));
        Assert.Equal(iconImage.Data, await fixture.Images.DownloadedImages.DerivedImageDataAsync(url, "64-Png"));
        Assert.True(Assert.Single(await fixture.ImageDatabase.FetchDownloadedImageUsageByLeastRecentAccessAsync()).IsIcon);
        Assert.Single(fixture.Requests);
        Assert.Null(Assert.Single(fixture.Activity.CompletedActivities).Error);
    }

    [Fact]
    public async Task FullSizeReaderImagesHonorNetworkPolicyButNotThumbnailDimensionExclusions()
    {
        byte[] original = Bitmap(32, 32);
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, original)));
        const string url = Home + "reader-small.bmp";
        fixture.NetworkAllowed = false;
        Assert.Null(await fixture.Thumbnails.FullSizeImageAsync(url));
        Assert.Empty(fixture.Requests);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
        fixture.NetworkAllowed = true;
        Assert.Equal(original, Assert.IsType<DownloadedImage>(await fixture.Thumbnails.FullSizeImageAsync(url)).Data);
        Assert.Null(await fixture.Thumbnails.SourceAsync(url));
        fixture.NetworkAllowed = false;
        Assert.Equal(original, Assert.IsType<DownloadedImage>(await fixture.Thumbnails.FullSizeImageAsync(url)).Data);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task SharedDiskSourceDoesNotLeaveASecondCopyInTheHttpResponseCache()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Bitmap(128, 128))));
        const string url = Home + "no-second-cache.bmp";
        Assert.NotNull(await fixture.Thumbnails.SourceAsync(url));
        Assert.False((await fixture.Downloader.DownloadAsync(url)).ReturnedFromCache);
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Fact]
    public async Task CorruptSharedDiskSourceIsRedownloadedRatherThanPermanentlyPoisoningTheUrl()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Bitmap(128, 128))));
        const string url = Home + "corrupt-source.bmp";
        var first = Assert.IsType<DownloadedImage>(await fixture.Thumbnails.SourceAsync(url));
        await File.WriteAllBytesAsync(first.Path, "not an image"u8.ToArray());
        var repaired = Assert.IsType<DownloadedImage>(await fixture.Thumbnails.SourceAsync(url));
        Assert.Equal(first.Path, repaired.Path);
        Assert.Equal(first.Data, repaired.Data);
        Assert.Equal(repaired.Data, await File.ReadAllBytesAsync(repaired.Path));
        Assert.Equal(2, fixture.Requests.Count);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
    }

    [Fact]
    public async Task NonImageThumbnailResponsesNotifyDecodeFallbackWithoutPersistingAFailure()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, "<html>Sign in</html>"u8.ToArray())));
        const string url = Home + "portal.png";
        string? decodeFailure = null;
        int permanentFailures = 0;
        fixture.Thumbnails.ImageDecodingFailed += (_, failedUrl) => decodeFailure = failedUrl;
        fixture.Thumbnails.DownloadFailed += (_, _) => permanentFailures++;
        Assert.Null(await fixture.Thumbnails.SourceAsync(url));
        Assert.Equal(url, decodeFailure);
        Assert.Equal(0, permanentFailures);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
        Assert.False(fixture.ImageDatabase.IsUnsuitableForThumbnail(url));
        decodeFailure = null;
        Assert.Null(await fixture.Thumbnails.SourceAsync(url));
        Assert.Null(decodeFailure);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    [InlineData(HttpStatusCode.RequestTimeout, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    public async Task ThumbnailFailureNotificationsFollowPersistedVerdictsAndExcludeTransientErrors(HttpStatusCode status, bool expected)
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(status, Image)));
        const string url = Home + "failed.png";
        string? notified = null;
        fixture.Thumbnails.DownloadFailed += (_, failedUrl) =>
        {
            Assert.True(fixture.ImageDatabase.RecentlyFailed(failedUrl));
            notified = failedUrl;
        };
        Assert.Null(await fixture.Thumbnails.SourceAsync(url));
        Assert.Equal(expected ? url : null, notified);
        Assert.Equal(expected, fixture.ImageDatabase.RecentlyFailed(url));
        if (!expected)
        {
            Assert.Null(await fixture.Thumbnails.SourceAsync(url));
            Assert.Single(fixture.Requests);
            fixture.Clock.Advance(TimeSpan.FromMinutes(37));
            Assert.Null(await fixture.Thumbnails.SourceAsync(url));
            Assert.Equal(2, fixture.Requests.Count);
            Assert.Null(notified);
        }
    }

    [Fact]
    public async Task ThumbnailNetworkPolicyDoesNotSuppressDiskHitsOrCreateFailureBackoff()
    {
        var original = Bitmap(128, 128);
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, original)));
        const string url = Home + "photo.bmp";
        fixture.NetworkAllowed = false;
        Assert.Null(await fixture.Thumbnails.SourceAsync(url));
        Assert.Empty(fixture.Requests);
        Assert.Empty(fixture.Activity.CompletedActivities);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
        fixture.NetworkAllowed = true;
        Assert.NotNull(await fixture.Thumbnails.SourceAsync(url));
        fixture.NetworkAllowed = false;
        Assert.NotNull(await fixture.Thumbnails.SourceAsync(url));
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task ThumbnailSourcesShareFourNetworkSlotsAndShutdownCancelsQueuedWork()
    {
        var firstFour = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int running = 0, checks = 0;
        await using var fixture = new Fixture(async (_, ct) =>
        {
            if (Interlocked.Increment(ref running) == 4) firstFour.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Unreachable");
        });
        var requests = Enumerable.Range(0, 4)
            .Select(index => fixture.Thumbnails.SourceAsync("https://host" + index / 2 + ".test/" + index + ".png")).ToList();
        await firstFour.Task.WaitAsync(TimeSpan.FromSeconds(10));
        fixture.NetworkPolicy = () =>
        {
            if (Interlocked.Increment(ref checks) == 2) queued.TrySetResult();
            return true;
        };
        requests.Add(fixture.Thumbnails.SourceAsync(Home + "4.png"));
        requests.Add(fixture.Thumbnails.SourceAsync(Home + "5.png"));
        await queued.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(4, Volatile.Read(ref running));
        await fixture.Thumbnails.DisposeAsync();
        foreach (var request in requests)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(Home + "4.png"));
        Assert.False(fixture.ImageDatabase.RecentlyFailed(Home + "5.png"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            fixture.Thumbnails.SourceAsync(Home + "after-stop.png"));
    }

    [Fact]
    public async Task CancelingOneThumbnailWaiterDoesNotCancelAnotherWaiter()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(async (_, ct) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Response(HttpStatusCode.OK, Bitmap(128, 128));
        });
        using var cancellation = new CancellationTokenSource();
        var canceled = fixture.Thumbnails.SourceAsync(Home + "photo.bmp", cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var retained = fixture.Thumbnails.SourceAsync(Home + "photo.bmp");
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        Assert.False(retained.IsCompleted);
        release.TrySetResult();
        Assert.NotNull(await retained);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task DroppedDownloadsAreTransientAndCanRetryWithoutNetworkBackoff()
    {
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, Image)));
        var limiter = new ThumbnailTaskQueue(1, 0);
        using var active = Assert.IsAssignableFrom<IDisposable>(await limiter.AcquireAsync());
        await using var resource = new ImageResourceDownloader(fixture.ImageDatabase,
            Path.Combine(fixture.CacheDirectory, "QueueTest"), new(512, DownloadQueue: limiter),
            ActivityOwner.ThumbnailDownloader, ActivityKind.DownloadThumbnail, fixture.Downloader);
        const string url = Home + "dropped.png";
        var dropped = await resource.FetchAsync(url, default);
        Assert.Null(dropped.Image);
        Assert.True(dropped.IsTransient);
        Assert.Empty(fixture.Requests);
        Assert.False(fixture.ImageDatabase.RecentlyFailed(url));
        active.Dispose();
        Assert.NotNull((await resource.FetchAsync(url, default)).Image);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task ResourceMemoryBudgetEvictsTheLeastRecentlyUsedEncodedImage()
    {
        var original = Bitmap(128, 128);
        await using var fixture = new Fixture((_, _) => Task.FromResult(Response(HttpStatusCode.OK, original)));
        await using var resource = new ImageResourceDownloader(fixture.ImageDatabase,
            Path.Combine(fixture.CacheDirectory, "Budgeted"),
            new(512, MemoryCacheByteLimit: original.LongLength * 2,
                NetworkAllowsDownloads: () => fixture.NetworkAllowed),
            ActivityOwner.ThumbnailDownloader, ActivityKind.DownloadThumbnail, fixture.Downloader);
        var first = Assert.IsType<DownloadedImage>((await resource.FetchAsync(Home + "a.bmp", default)).Image);
        var second = Assert.IsType<DownloadedImage>((await resource.FetchAsync(Home + "b.bmp", default)).Image);
        Assert.NotNull((await resource.FetchAsync(first.Url, default)).Image);
        Assert.NotNull((await resource.FetchAsync(Home + "c.bmp", default)).Image);
        File.Delete(first.Path);
        File.Delete(second.Path);
        fixture.NetworkAllowed = false;
        Assert.NotNull((await resource.FetchAsync(first.Url, default)).Image);
        Assert.Null((await resource.FetchAsync(second.Url, default)).Image);
        Assert.Equal(3, fixture.Requests.Count);
    }

    [Fact]
    public void WordPressSizingQueriesAreRemovedOnlyForUploadUrls()
    {
        Assert.Equal("https://site.test/wp-content/uploads/icon.png",
            FeedImageDownloader.SanitizedIconUrl("https://site.test/wp-content/uploads/icon.png?w=32#small"));
        Assert.Equal("https://site.test/icon.png?w=32", FeedImageDownloader.SanitizedIconUrl("https://site.test/icon.png?w=32"));
    }

    private static HttpResponseMessage HtmlResponse(string head) => Response(HttpStatusCode.OK, Encoding.UTF8.GetBytes("<head>" + head + "</head>"));
    private static HttpResponseMessage Response(HttpStatusCode status, byte[]? data = null) => new(status) { Content = new ByteArrayContent(data ?? []) };

    private static void AssertPngSize(byte[] data, int width, int height)
    {
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, data[..8]);
        Assert.Equal(width, BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16)));
        Assert.Equal(height, BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20)));
    }

    private static byte[] Bitmap(int width, int height)
    {
        int stride = (width * 3 + 3) / 4 * 4;
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write((ushort)0x4d42);
        writer.Write(54 + stride * height);
        writer.Write(0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(width); writer.Write(height);
        writer.Write((ushort)1); writer.Write((ushort)24);
        writer.Write(0); writer.Write(stride * height);
        writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++) writer.Write(new byte[] { 0, 0, 255 });
            writer.Write(new byte[stride - width * 3]);
        }
        return output.ToArray();
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "feed-images-" + Guid.NewGuid().ToString("N"));
        private readonly HttpClient _http;
        private readonly Downloader _downloader;
        private readonly int? _maxPixelSize;
        private readonly DownloadedImageCache _downloadedImages;
        public TestClock Clock { get; } = new();
        public ImageDatabase ImageDatabase { get; }
        public HtmlMetadataDatabase HtmlDatabase { get; }
        public HtmlMetadataDownloader Metadata { get; }
        public FeedImageDownloader Images { get; private set; }
        public ThumbnailDownloader Thumbnails { get; }
        public Downloader Downloader => _downloader;
        public bool NetworkAllowed { get; set; } = true;
        public Func<bool>? NetworkPolicy { get; set; }
        public ActivityLogger Activity { get; }
        public string CacheDirectory => Path.Combine(_directory, "Caches");
        public string LegacyDirectory => Path.Combine(_directory, "Favicons");
        public string NativePath(string url) => Path.Combine(CacheDirectory, "DownloadedImages", url.Md5Hex());
        public string LegacyPath(string url, string extension) => Path.Combine(LegacyDirectory, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))) + extension);
        public ConcurrentQueue<string> Requests { get; } = new();
        public Fixture(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond,
            int? maxPixelSize = null, bool persistentMetadata = false)
        {
            ImageDatabase = new(persistentMetadata ? Path.Combine(_directory, "Images.db") : ":memory:", Clock);
            HtmlDatabase = new(":memory:", Clock);
            var handler = new Handler(async (request, ct) =>
            {
                Requests.Enqueue(request.RequestUri!.AbsoluteUri);
                return await respond(request, ct);
            });
            _http = new(handler);
            _downloader = new Downloader(_http, Clock);
            _maxPixelSize = maxPixelSize;
            Activity = new ActivityLogger(Clock);
            Metadata = new(HtmlDatabase, _downloader, Clock, Activity);
            _downloadedImages = new(ImageDatabase, CacheDirectory, _downloader, Clock, Activity,
                networkAllowsUpdates: () => NetworkPolicy?.Invoke() ?? NetworkAllowed);
            Images = CreateImages();
            Thumbnails = new(ImageDatabase, CacheDirectory, () => NetworkPolicy?.Invoke() ?? NetworkAllowed,
                _downloader, Clock, Activity, _downloadedImages);
        }
        private FeedImageDownloader CreateImages()
            => new(ImageDatabase, Metadata, CacheDirectory, _downloader, Clock, Activity, _maxPixelSize,
                _downloadedImages);
        public async Task ReopenImagesAsync()
        {
            await Images.DisposeAsync();
            Images = CreateImages();
        }
        public async ValueTask DisposeAsync()
        {
            await Images.DisposeAsync();
            await Thumbnails.DisposeAsync();
            await _downloadedImages.DisposeAsync();
            await Metadata.DisposeAsync();
            ImageDatabase.Dispose();
            HtmlDatabase.Dispose();
            _http.Dispose();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }
    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }
}
