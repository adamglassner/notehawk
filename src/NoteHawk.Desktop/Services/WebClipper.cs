using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using NoteHawk.Models;

namespace NoteHawk.Services;

public enum ClipMode { Article, FullPage, Bookmark }

/// <summary>
/// The web clipper: saves a web page into a section. Article keeps just the main story (no menus, ads or comments),
/// Full page keeps everything readable, Bookmark keeps the title, link, summary and main picture. Pictures are
/// downloaded into the page, and every clip starts with a link back to where it came from.
/// </summary>
public static partial class WebClipper
{
    private const int MaxPictures = 40;
    private const long MaxPictureBytes = 15L * 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = true };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36 NoteHawk/0.8");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.8");
        http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.8");
        return http;
    }

    /// <summary>Turns "example.com/page" into a full web address, or null if it doesn't look like one.</summary>
    public static Uri? Normalize(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || text.Contains(' ')) return null;
        if (!text.Contains("://")) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Contains('.') ? uri : null;
    }

    /// <summary>Downloads and clips a page into <paramref name="section"/>. Throws with a readable message on failure.</summary>
    public static async Task<Note> ClipAsync(Uri url, ClipMode mode, Section section)
    {
        string html;
        Uri final;
        try
        {
            using var response = await Http.GetAsync(url);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"The site answered {(int)response.StatusCode} ({response.ReasonPhrase}).");
            string type = response.Content.Headers.ContentType?.MediaType ?? "text/html";
            if (!type.Contains("html")) throw new InvalidOperationException($"That address isn't a web page (it's {type}). Download it and attach it to a page instead.");
            html = await response.Content.ReadAsStringAsync();
            final = response.RequestMessage?.RequestUri ?? url;
        }
        catch (HttpRequestException e) { throw new InvalidOperationException("Couldn't reach that page: " + e.Message); }
        catch (TaskCanceledException) { throw new InvalidOperationException("The page took too long to answer."); }
        return await ClipHtmlAsync(html, final, mode, section);
    }

    /// <summary>Clips HTML you already have (the self-test uses this).</summary>
    public static async Task<Note> ClipHtmlAsync(string html, Uri url, ClipMode mode, Section section)
    {
        var page = new HtmlDocument { OptionFixNestedTags = true };
        page.LoadHtml(html);
        string title = Meta(page, "og:title") ?? HtmlToFlow.TitleOf(html) ?? url.Host;
        title = WebUtility.HtmlDecode(title).Trim();
        string body = mode switch
        {
            ClipMode.Bookmark => BookmarkHtml(page, url, title),
            ClipMode.FullPage => FullPageHtml(page),
            _ => ArticleHtml(page),
        };
        var content = new HtmlDocument();
        content.LoadHtml("<body>" + body + "</body>");
        MakeAbsolute(content, url);

        // Download the pictures first (the converter asks for each one by node).
        var pictures = new Dictionary<string, string?>();
        foreach (var img in content.DocumentNode.Descendants("img").Take(MaxPictures))
        {
            string src = img.GetAttributeValue("src", "");
            if (src.Length == 0 || pictures.ContainsKey(src) || Tiny(img)) continue;
            pictures[src] = await DownloadPicture(src);
        }

        string when = DateTime.Now.ToString("MMMM d, yyyy h:mm tt", CultureInfo.GetCultureInfo("en-US"));
        string header = $"<p><i>Clipped from <a href=\"{WebUtility.HtmlEncode(url.AbsoluteUri)}\">{WebUtility.HtmlEncode(url.Host.Replace("www.", ""))}</a> on {when}</i></p><hr/>";
        string finalHtml = "<html><body>" + header + content.DocumentNode.SelectSingleNode("//body")!.InnerHtml + "</body></html>";
        var doc = HtmlToFlow.Convert(finalHtml, node =>
        {
            string src = node.GetAttributeValue("src", "");
            return pictures.TryGetValue(src, out var stored) ? stored : null;
        });

        var note = NoteStore.AddNote(section, title);
        note.Xaml = Views.NoteEditor.SaveDocument(doc);
        note.Text = Views.NoteEditor.PlainText(doc);
        if (!note.Tags.Contains("web clip")) note.Tags.Add("web clip");
        note.Edited = DateTime.Now;
        NoteStore.Commit();
        return note;
    }

    private static async Task<string?> DownloadPicture(string src)
    {
        try
        {
            if (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var m = DataUri().Match(src);
                return m.Success ? ImageStore.Save(Convert.FromBase64String(m.Groups[2].Value), "." + m.Groups[1].Value.Replace("jpeg", "jpg").Replace("svg+xml", "svg")) : null;
            }
            using var response = await Http.GetAsync(src, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) return null;
            string type = response.Content.Headers.ContentType?.MediaType ?? "";
            if (response.Content.Headers.ContentLength > MaxPictureBytes) return null;
            string ext = type switch
            {
                "image/png" => ".png", "image/jpeg" or "image/jpg" => ".jpg", "image/gif" => ".gif", "image/bmp" => ".bmp", "image/webp" => ".webp",
                _ => ImageStore.IsImageFile(new Uri(src).AbsolutePath) ? System.IO.Path.GetExtension(new Uri(src).AbsolutePath) : "",
            };
            if (ext.Length == 0) return null; // SVG and others WPF can't show
            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (bytes.Length == 0 || bytes.Length > MaxPictureBytes) return null;
            string name = ImageStore.Save(bytes, ext);
            return ImageStore.Load(name) != null ? name : null; // only pictures Windows can show
        }
        catch { return null; }
    }

    private static bool Tiny(HtmlNode img) =>
        int.TryParse(img.GetAttributeValue("width", ""), out var w) && w <= 2 || int.TryParse(img.GetAttributeValue("height", ""), out var h) && h <= 2;

    private static string? Meta(HtmlDocument page, string name)
    {
        var node = page.DocumentNode.SelectSingleNode($"//meta[@property='{name}']") ?? page.DocumentNode.SelectSingleNode($"//meta[@name='{name}']");
        string? v = node?.GetAttributeValue("content", "");
        return string.IsNullOrWhiteSpace(v) ? null : v;
    }

    // ===== The three kinds of clip =====

    private static readonly string[] Junk = ["script", "style", "noscript", "iframe", "svg", "form", "button", "input", "select", "textarea", "template", "canvas", "video", "audio", "object", "embed"];
    private static readonly string[] Chrome = ["nav", "header", "footer", "aside", "dialog"];

    private static void Clean(HtmlNode root, bool article)
    {
        foreach (var n in root.Descendants().Where(n => n.NodeType == HtmlNodeType.Comment).ToList()) n.Remove();
        foreach (var n in root.Descendants().Where(n => Junk.Contains(n.Name)).ToList()) n.Remove();
        if (!article) return;
        foreach (var n in root.Descendants().Where(n => Chrome.Contains(n.Name)).ToList()) n.Remove();
        foreach (var n in root.Descendants().Where(n => n.NodeType == HtmlNodeType.Element && LooksLikeClutter(n)).ToList()) n.Remove();
    }

    private static bool LooksLikeClutter(HtmlNode n)
    {
        if (n.Name is "body" or "html" or "article" or "main") return false;
        string role = n.GetAttributeValue("role", "");
        if (role is "navigation" or "banner" or "complementary" or "contentinfo" or "dialog" or "alert") return true;
        if (n.GetAttributeValue("aria-hidden", "") == "true" || n.GetAttributeValue("hidden", null) != null) return true;
        string key = (n.GetAttributeValue("class", "") + " " + n.GetAttributeValue("id", "")).ToLowerInvariant();
        return key.Length > 1 && Clutter().IsMatch(key) && !Content().IsMatch(key);
    }

    private static string ArticleHtml(HtmlDocument page)
    {
        var body = page.DocumentNode.SelectSingleNode("//body") ?? page.DocumentNode;
        Clean(body, article: true);
        var best = body.Descendants("article").OrderByDescending(TextLength).FirstOrDefault(a => TextLength(a) > 200)
                   ?? body.Descendants("main").OrderByDescending(TextLength).FirstOrDefault(a => TextLength(a) > 200)
                   ?? Densest(body)
                   ?? body;
        return best.InnerHtml;
    }

    /// <summary>The element holding the most paragraph text (the story, usually).</summary>
    private static HtmlNode? Densest(HtmlNode body)
    {
        var scores = new Dictionary<HtmlNode, double>();
        foreach (var p in body.Descendants("p"))
        {
            int len = TextLength(p);
            if (len < 25) continue;
            double score = 1 + len / 100.0 + p.InnerText.Count(c => c == ',');
            if (p.ParentNode is { } parent) scores[parent] = scores.GetValueOrDefault(parent) + score;
            if (p.ParentNode?.ParentNode is { } grand) scores[grand] = scores.GetValueOrDefault(grand) + score / 2;
        }
        return scores.Count == 0 ? null : scores.MaxBy(kv => kv.Value).Key;
    }

    private static int TextLength(HtmlNode n) => WebUtility.HtmlDecode(n.InnerText).Trim().Length;

    private static string FullPageHtml(HtmlDocument page)
    {
        var body = page.DocumentNode.SelectSingleNode("//body") ?? page.DocumentNode;
        Clean(body, article: false);
        return body.InnerHtml;
    }

    private static string BookmarkHtml(HtmlDocument page, Uri url, string title)
    {
        string? description = Meta(page, "og:description") ?? Meta(page, "description") ?? Meta(page, "twitter:description");
        string? image = Meta(page, "og:image") ?? Meta(page, "twitter:image");
        string site = Meta(page, "og:site_name") ?? url.Host.Replace("www.", "");
        var sb = new System.Text.StringBuilder();
        sb.Append($"<h2><a href=\"{WebUtility.HtmlEncode(url.AbsoluteUri)}\">{WebUtility.HtmlEncode(title)}</a></h2>");
        sb.Append($"<p>{WebUtility.HtmlEncode(site)}</p>");
        if (description != null) sb.Append($"<p>{WebUtility.HtmlEncode(WebUtility.HtmlDecode(description))}</p>");
        if (image != null) sb.Append($"<p><img src=\"{WebUtility.HtmlEncode(image)}\" width=\"480\"/></p>");
        return sb.ToString();
    }

    /// <summary>Relative links and pictures become full addresses; lazy-loaded pictures get their real source.</summary>
    private static void MakeAbsolute(HtmlDocument doc, Uri baseUrl)
    {
        foreach (var img in doc.DocumentNode.Descendants("img").ToList())
        {
            string src = img.GetAttributeValue("src", "");
            foreach (var lazy in new[] { "data-src", "data-original", "data-lazy-src", "data-url" })
                if ((src.Length == 0 || src.StartsWith("data:image/gif") || src.StartsWith("data:image/svg")) && img.GetAttributeValue(lazy, "") is { Length: > 0 } real) src = real;
            if ((src.Length == 0 || src.StartsWith("data:image/gif")) && img.GetAttributeValue("srcset", "") is { Length: > 0 } set)
                src = set.Split(',').Select(s => s.Trim().Split(' ')[0]).LastOrDefault(s => s.Length > 0) ?? src;
            if (src.Length == 0) { img.Remove(); continue; }
            img.SetAttributeValue("src", Absolute(baseUrl, src));
            img.Attributes.Remove("srcset");
        }
        foreach (var a in doc.DocumentNode.Descendants("a"))
        {
            string href = a.GetAttributeValue("href", "");
            if (href.Length > 0 && !href.StartsWith('#') && !href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) a.SetAttributeValue("href", Absolute(baseUrl, href));
        }
    }

    private static string Absolute(Uri baseUrl, string link)
    {
        link = WebUtility.HtmlDecode(link);
        if (link.StartsWith("data:")) return link;
        return Uri.TryCreate(baseUrl, link, out var u) ? u.AbsoluteUri : link;
    }

    [GeneratedRegex(@"(comment|share|social|sidebar|footer|masthead|navbar|\bnav\b|menu|promo|advert|\bads?\b|ad-|sponsor|cookie|consent|newsletter|related|recommend|subscribe|signup|popup|modal|breadcrumb|toolbar|widget|outbrain|taboola)")]
    private static partial Regex Clutter();

    [GeneratedRegex(@"(article|content|story|post-body|entry|main|body-text)")]
    private static partial Regex Content();

    [GeneratedRegex(@"^data:image/([a-z+]+);base64,(.+)$", RegexOptions.Singleline)]
    private static partial Regex DataUri();
}
