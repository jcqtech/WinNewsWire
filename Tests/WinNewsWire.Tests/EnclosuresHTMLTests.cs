using WinNewsWire.AppShared.ArticleRendering;
using WinNewsWire.Articles;
using Xunit;

namespace WinNewsWire.AppShared.Tests;

public sealed class EnclosuresHTMLTests
{
    private static Attachment Image(string url, string? mime = null, string? title = null, long? size = null,
        long? duration = null, long? width = null, long? height = null, Attachment.AttachmentMedium? medium = null)
        => Attachment.Create(null, url, mime, title, size, duration, width, height, medium)!;
    private static HashSet<string> Identities(string body) => ArticleRenderer.BodyImageIdentities(body, "");
    private static Attachment? Primary(string body, string? image = null, string? thumbnail = null, params Attachment[] attachments)
        => ArticleRenderer.PrimaryImage(image, thumbnail, attachments, body, Identities(body), "");

    [Fact]
    public void PodcastEpisodeGetsArtworkAndAudioPlayer()
    {
        var attachment = Image("http://traffic.libsyn.com/atpfm/atp311.mp3", "audio/mpeg", size: 54919661, duration: 6849,
            medium: Attachment.AttachmentMedium.Audio);
        const string body = "<ul><li>Facebook\u2019s Onavo scam</li><li>Apple\u2019s FaceTime bug</li></ul>";
        const string artwork = "http://static1.squarespace.com/static/513abd71e4b0fe58c655c105/t/52c45a37e4b0a77a5034aa84/1388599866232/1500w/Artwork.jpg";
        var media = ArticleRenderer.PrimaryMedia(artwork, null, [attachment], null, body, Identities(body), "", true)!.Value;
        Assert.StartsWith($"<div class=\"nnw-primary-media\"><div class=\"nnw-primary-image\"><img src=\"{artwork}\" alt=\"\"></div><div class=\"nnw-enclosure nnw-enclosure-audio\"><audio controls preload=\"none\" src=\"http://traffic.libsyn.com/atpfm/atp311.mp3\"></audio>", media.Html);
        Assert.Contains("<a href=\"http://traffic.libsyn.com/atpfm/atp311.mp3\">atp311.mp3</a> \u00b7 1:54:09 \u00b7 ", media.Html);
        Assert.Equal(new HashSet<string> { artwork, attachment.URL! }, media.Urls);
    }

    [Fact]
    public void VideoEpisodeGetsVideoPlayerWithPoster()
    {
        const string video = "https://pscrb.fm/rss/p/mgln.ai/e/294/cdn.twit.tv/video/twit/twit1108/twit1108_h264m_1920x1080.mp4";
        var attachment = Image(video, "video/mp4", size: 3010290787, medium: Attachment.AttachmentMedium.Video);
        const string body = "<p>Are we headed for a slow-motion collapse of the AI bubble, or is this just the next phase of tech\u2019s endless hype cycle?</p>";
        const string poster = "https://elroy.twit.tv/sites/default/files/styles/twit_thumb_720x405/public/images/episodes/2026/11/863590/hero/TWIT1108_thumbnail.jpg";
        var media = ArticleRenderer.PrimaryMedia(poster, null, [attachment],
            "TWiT 1108: Bad AI Vibes - Why Tech Leaders Miss the Mark on AI\u2019s Real Impact", body, Identities(body), "", true)!.Value;
        Assert.Equal($"<div class=\"nnw-primary-media\"><div class=\"nnw-enclosure nnw-enclosure-video\"><video controls preload=\"metadata\" playsinline src=\"{video}\" poster=\"{poster}\"></video></div></div>", media.Html);
        Assert.Equal(new HashSet<string> { video, poster }, media.Urls);
    }

    [Fact]
    public void PrimaryImageUsesMatchingAttachment()
    {
        const string url = "https://example.com/uploads/2026/11/heron.jpg";
        var attachment = Image(url, "image/jpeg", "Great blue heron at Green Lake", width: 1200, height: 800);
        var image = Primary("<p>Spotted this morning on the north shore.</p>", url, null, attachment);
        Assert.NotNull(image);
        Assert.Equal($"<div class=\"nnw-primary-image\"><img src=\"{url}\" alt=\"Great blue heron at Green Lake\" title=\"Great blue heron at Green Lake\" width=\"1200\" height=\"800\"><div class=\"nnw-primary-image-caption\">Great blue heron at Green Lake</div></div>",
            ArticleRenderer.PrimaryImageHtml(image, null, ""));
    }

    [Fact]
    public void PrimaryImageCaptionDroppedWhenSameAsArticleTitle()
    {
        const string url = "https://example.com/uploads/2026/11/heron.jpg";
        var image = Image(url, "image/jpeg", "Great Blue Heron at Green Lake");
        Assert.Equal($"<div class=\"nnw-primary-image\"><img src=\"{url}\" alt=\"Great Blue Heron at Green Lake\" title=\"Great Blue Heron at Green Lake\"></div>",
            ArticleRenderer.PrimaryImageHtml(image, "Great blue heron at Green Lake ", ""));
    }

    [Fact]
    public void PrimaryImageCaptionDroppedWhenSameAsArticleTitleExceptNonBreakingSpace()
    {
        const string url = "https://www.apple.com/newsroom/images/2026/10/apple-unveils-groundbreaking-macbook-pro-with-proled-xdr-display/tile/Apple-MacBook-Pro-with-PROLED-XDR-Display-Touch-experience-261028-lp.jpg.og.jpg";
        var image = Image(url, "image/jpeg", "Apple unveils groundbreaking MacBook\u00a0Pro with PROLED XDR Display");
        Assert.DoesNotContain("nnw-primary-image-caption",
            ArticleRenderer.PrimaryImageHtml(image, "Apple unveils groundbreaking MacBook Pro with PROLED XDR Display\n", ""));
    }

    [Fact]
    public void PrimaryImageSkippedWhenBodyHasResizedCopy()
        => Assert.Null(Primary("<p><img src=\"https://example.com/uploads/2026/11/heron-1024x683.jpg\"></p>",
            "https://example.com/uploads/2026/11/heron.jpg"));

    [Fact]
    public void PrimaryImageSkippedWhenBodyHasEngadgetCopy()
    {
        const string url = "https://www.engadget.com/img/gallery/nhtsa-investigates-if-waymo-robotaxis-are-still-running-school-bus-stop-signs/l-intro-1794240937.jpg";
        var attachment = Image(url, "image/jpg", size: 384418);
        const string body = "The latest probe questions the effectiveness of Waymo's software recall from 2025.<p><img src=\"https://www.engadget.com/img/gallery/nhtsa-investigates-if-waymo-robotaxis-are-still-running-school-bus-stop-signs/intro-1794240937.jpg\" /></p>";
        Assert.Null(Primary(body, null, url, attachment));
    }

    [Fact]
    public void PrimaryImageSkippedWhenBodyHasSubstackTopImage()
    {
        const string url = "https://substack-post-media.s3.amazonaws.com/public/images/2c9ce7c8-f3df-4d86-b18f-f3a322cd6dc7_2560x1440.png";
        var attachment = Image(url, "image/jpeg");
        const string body = "<div class=\"captioned-image-container\"><figure><img src=\"https://substackcdn.com/image/fetch/$s_!9yvA!,w_1456,c_limit,f_auto,q_auto:good,fl_progressive:steep/https%3A%2F%2Fsubstack-post-media.s3.amazonaws.com%2Fpublic%2Fimages%2F55fb8931-3455-417c-bc8f-35eda57075d3_848x444.webp\" width=\"848\" height=\"444\" data-attrs=\"{&quot;src&quot;:&quot;https://substack-post-media.s3.amazonaws.com/public/images/55fb8931-3455-417c-bc8f-35eda57075d3_848x444.webp&quot;,&quot;belowTheFold&quot;:false,&quot;topImage&quot;:true}\" class=\"sizing-normal\" alt=\"\"><figcaption class=\"image-caption\">Getty Images/Silver Bulletin illustration.</figcaption></figure></div><p>Jensen Huang, the CEO of Nvidia, one of the world\u2019s most valuable companies.</p>";
        Assert.Null(Primary(body, null, null, attachment));
    }

    [Fact]
    public void PrimaryImageSkippedWhenBodyHasBrettTerpstraCopy()
    {
        const string excursions = "https://cdn3.brettterpstra.com/uploads/2017/03/web-exc-map.7542.jpg";
        var attachment = Image(excursions, medium: Attachment.AttachmentMedium.Image);
        Assert.Null(Primary("<p><img src=\"https://cdn3.brettterpstra.com/uploads/2017/03/web-exc-map.jpg\"></p>", null, excursions, attachment));
        const string nvalt = "https://cdn3.brettterpstra.com/uploads/2026/11/nvalt-extensions-rb_fb.7542.jpg";
        var nvaltAttachment = Image(nvalt, medium: Attachment.AttachmentMedium.Image);
        Assert.Null(Primary("<p><img src=\"https://cdn3.brettterpstra.com/uploads/2026/11/nvalt-extensions-rb.7542.jpg\" width=\"800\" height=\"226\" style=\"margin:0 auto;clear:both;\" class=\"header\" /></p>",
            null, nvalt, nvaltAttachment));
    }

    [Fact]
    public void PrimaryImageSkipsBloggerThumbnail()
    {
        const string thumbnail = "https://blogger.googleusercontent.com/img/b/R29vZ2xl/AVvXsEg5OGZfA2gPDijOTJL2tNo2wUkYs-DXIKggX_5wC9q_hW9MKYqQILTbFBYIGjpWTCONO9Jl-K-wwzVayA9kGXDhzUTFj8wKlpEQq6eN2lTxUMrShypf0MuuZCbK_qe3wPdfo2oQbP8K3mBC2o7kjtOYVuX2Da036hDaCjHEMVzxQV2iPImiFnxn2_UY1eU/s72-w395-h279-c/Screenshot%202026-11-12%20at%207.24.04%E2%80%AFPM.png";
        const string body = "<p>Our current weather is being profoundly influenced by El Nino.</p><img border=\"0\" data-original-height=\"618\" data-original-width=\"874\" height=\"279\" src=\"https://blogger.googleusercontent.com/img/b/R29vZ2xl/AVvXsEg5OGZfA2gPDijOTJL2tNo2wUkYs-DXIKggX_5wC9q_hW9MKYqQILTbFBYIGjpWTCONO9Jl-K-wwzVayA9kGXDhzUTFj8wKlpEQq6eN2lTxUMrShypf0MuuZCbK_qe3wPdfo2oQbP8K3mBC2o7kjtOYVuX2Da036hDaCjHEMVzxQV2iPImiFnxn2_UY1eU/w395-h279/Screenshot%202026-11-12%20at%207.24.04%E2%80%AFPM.png\" width=\"395\" />";
        Assert.Null(Primary(body, null, thumbnail));
    }

    [Fact]
    public void PrimaryImageShownWhenBodyHasDifferentImages()
    {
        const string url = "https://cdn.theatlantic.com/thumbor/B7c5YtilnEF096Q7ZAci_1k_NF8=/media/img/mt/2026/11/2026_11_05_michigan_senate_4/original.jpg";
        const string body = "<figure class=\"full-width\"><img src=\"https://cdn.theatlantic.com/thumbor/0ETPM-UWHuoYrFvGb63KD7sdkg8=/https://cdn.theatlantic.com/media/img/posts/2026/11/2026_11_05_michigan_senate_5/original.jpg\" width=\"982\" height=\"737\" alt=\"people talk at a dinner at a restaurant\"></figure>";
        Assert.Equal(url, Primary(body, null, null, Image(url))?.URL);
    }

    [Fact]
    public void PrimaryImageShownWhenBodyHasOnlyVideoEmbed()
    {
        const string url = "https://cdn.theatlantic.com/thumbor/s_Z10FAOXCdfHK2Nt6l15hAJjZM=/0x25:1919x1104/media/img/mt/2026/11/Elaine_Scarry_Permanent_Questions_Ollie_Artwork_/original.jpg";
        const string body = "<p><iframe allowfullscreen=\"\" height=\"315\" src=\"https://www.youtube.com/embed/oymND7-uO-o?si=1WXJG8rZ_IaHorMQ\" title=\"YouTube video player\" width=\"560\"></iframe></p>";
        Assert.Equal(url, Primary(body, null, null, Image(url))?.URL);
    }

    [Fact]
    public void PrimaryImageSkippedWhenBodyEmbedsItsYouTubeVideo()
    {
        const string url = "https://substackcdn.com/image/youtube/w_728,c_limit/V1DtMzaVvfA";
        const string body = "<div id=\"youtube2-V1DtMzaVvfA\" class=\"youtube-wrap\"><div class=\"youtube-inner\"><iframe src=\"https://www.youtube-nocookie.com/embed/V1DtMzaVvfA?rel=0&amp;autoplay=0&amp;showinfo=0&amp;enablejsapi=0\" frameborder=\"0\" loading=\"lazy\" width=\"728\" height=\"409\"></iframe></div></div>";
        Assert.Null(Primary(body, null, null, Image(url, "image/jpeg", size: 0)));
    }

    [Fact]
    public void ShortUntitledPostHasNoPrimaryImage()
    {
        const string url = "https://files.mastodon.social/media_attachments/files/113/464/528/402/475/066/original/7a5c5bd1e2a41a3b.jpeg";
        var attachment = Image(url, "image/jpeg", medium: Attachment.AttachmentMedium.Image);
        const string body = "<p>Fog over Lake Union this morning. The seaplanes are grounded.</p>";
        Assert.True(ArticleRenderer.IsShortUntitledPost(null, body));
        Assert.False(ArticleRenderer.IsShortUntitledPost("Fog", body));
        Assert.Null(ArticleRenderer.PrimaryMedia(null, null, [attachment], null, body, Identities(body), "", false));
        Assert.Contains(url, ArticleRenderer.EnclosuresHtml([attachment], body, Identities(body), null, ""));
    }

    [Fact]
    public void PrimaryImageFallsBackToThumbnail()
    {
        const string thumbnail = "https://media.wired.com/photos/6aee77f4ece1c19963602401/master/pass/gear-nyt-cooking-ai-assistant.jpg";
        const string body = "The New York Times has added a beta feature to its Cooking app that helps readers swap ingredients or adjust recipes to suit their needs. It mostly hits the mark.";
        Assert.Equal(thumbnail, Primary(body, null, thumbnail)?.URL);
    }

    [Fact]
    public void ImageEnclosureAlreadyInBodyIsSkipped()
    {
        const string url = "https://storage.googleapis.com/gweb-cloudblog-publish/images/hero.max-1000x1000.png?w=1000&h=500";
        var attachment = Image(url, width: 1000, height: 500, medium: Attachment.AttachmentMedium.Image);
        const string body = "<p><img src=\"https://storage.googleapis.com/gweb-cloudblog-publish/images/hero.max-1000x1000.png?w=1000&amp;h=500\"></p>";
        Assert.Empty(ArticleRenderer.EnclosuresHtml([attachment], body, Identities(body), null, ""));
    }

    [Fact]
    public void ImageEnclosureCopyInBodyIsSkipped()
    {
        const string url = "https://cdn.theatlantic.com/thumbor/uIb4bjseN9GStI6B22iXaQrrOQU=/0x936:2400x2287/media/img/2026/11/Mittens_hi_res/original.jpg";
        const string body = "<figure><img src=\"https://cdn.theatlantic.com/thumbor/XHxMrVONnyavd9kLpZD6DGfTxbo=/https://cdn.theatlantic.com/media/img/posts/2026/11/Mittens_hi_res/original.jpg\" alt=\"a pair of mittens\"></figure>";
        Assert.Empty(ArticleRenderer.EnclosuresHtml([Image(url)], body, Identities(body), null, ""));
    }
}
